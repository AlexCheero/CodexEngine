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
    internal readonly List<CollisionNode> Bodies = new();
    internal bool InWorld, Released;
    /// <summary>What is in its file, as of what was read last (a hash).</summary>
    internal string Hash;
    internal readonly List<Entity> Roots = new();

    /// <summary>What is in it to look at: drawn by <c>SceneryGatherSystem</c>.</summary>
    public ReadOnlySpan<SceneryItem> Scenery => Now.Cell.Scenery;
    /// <summary>A far cell's (<see cref="CellKey.Level"/> above 0): whose the pieces of its scenery are, in their order. Empty for the nearest cells.</summary>
    public ReadOnlySpan<SceneryHome> Homes => Now.Cell.Homes;
    /// <summary>The tiles of the ground it lies on.</summary>
    public ReadOnlySpan<(int X, int Z)> Tiles => Now.Cell.Tiles;
    /// <summary>A far cell's own ground, coarser than what one stands on.</summary>
    public ReadOnlySpan<TerrainTile> FarTiles => Now.Cell.Ground;
    /// <summary>Another number after it was replaced by another bake's (<see cref="SceneCells.Watch"/>).</summary>
    public int Revision { get; internal set; }
    /// <summary>The topmost entities it spawned, also those the game has deleted since.</summary>
    public IReadOnlyList<Entity> Spawned => Roots;
    /// <summary>The bytes the game's bake put into the cell under a name (<see cref="SceneBlocks"/>); empty: there are none.</summary>
    public ReadOnlyMemory<byte> Block(string name) => Now.Cell.Blocks.GetValueOrDefault(name);
}

/// <summary>A cell's file read and made ready, on a worker.</summary>
sealed class CellContents(BakedCell cell) : IDisposable
{
    public readonly BakedCell Cell = cell;
    /// <summary>What there is to collide with, the meshes it is put together from in <see cref="Parts"/>. Taken by the bodies when it comes into the world.</summary>
    public readonly List<PreparedShape> Shapes = new();
    /// <summary>The shapes it has, held so that the next cell finds them made.</summary>
    public ShapeSlot[] Parts = [];
    public readonly List<PrefabLibrary.Reading> Prefabs = new();
    public TileSlot[] Tiles = [];
    public void Dispose() { foreach (var shape in Shapes) shape.Dispose(); Shapes.Clear(); }
}

/// <summary>A mesh's shape, made once for all the cells that have it.</summary>
sealed class ShapeSlot(string name)
{
    public readonly string Name = name;
    public readonly object Gate = new();
    /// <summary>Null when made: the mesh has nothing to collide with.</summary>
    public PreparedShape Shape;
    public bool Made;
    public int Held;
}

/// <summary>A terrain tile, read once for all the cells that lie on it.</summary>
sealed class TileSlot(int x, int z)
{
    public readonly int X = x, Z = z;
    public readonly object Gate = new();
    public TerrainTile Tile;
    /// <summary>The tile's collision, made with it on the worker, until the ground's bodies take it.</summary>
    public PreparedShape Ground;
    public bool GroundMade;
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
/// scene has one and the world has none. Where the bake made far cells too (<see cref="SceneFar"/>) the same streamer brings them: their scenery
/// is drawn while no nearer cell is there for it, and their ground is in <see cref="FarGrounds"/>. A world may have several scenes, each with such a pair; the first is the world's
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
    readonly HashSet<CellKey> shown = new();
    readonly List<Entity> root = new();

    // Shared with the workers.
    readonly object gate = new();
    readonly HashSet<SceneCell> held = new();
    readonly Dictionary<(int X, int Z), TileSlot> tiles = new();
    readonly Dictionary<string, ShapeSlot> shapes = new(StringComparer.Ordinal);
    readonly HashSet<string> prepared = new(StringComparer.Ordinal);
    volatile BakedScene scene;
    readonly TerrainSettings terrainSettings;
    readonly Terrain[] farGrounds = [];
    readonly TerrainSettings[] farSettings = [];
    /// <summary>How many far cells in the world have a tile of a far ground: those on their borders have the same ones.</summary>
    readonly Dictionary<(int Level, int X, int Z), int> farTiles = new();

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
            string path = Path.Combine(folder, BakedScene.Terrain, TerrainFiles.SettingsFile);
            try { terrainSettings = TerrainSettings.Parse(File.ReadAllText(path)); }
            catch (InvalidDataException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
            if (!world.TryService(out Terrain there)) world.SetService(there = new Terrain(terrainSettings));
            Terrain = there;
            if (collision != null) ground = set.Ground(collision, there, layer);
            farSettings = scene.FarGrounds(terrainSettings);
            farGrounds = Array.ConvertAll(farSettings, s => new Terrain(s));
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
    /// <summary>The bytes the game's bake put into the scene as a whole under a name (<see cref="SceneBlocks"/>); empty: there are none.</summary>
    public ReadOnlyMemory<byte> Block(string name) => blocks?.GetValueOrDefault(name);
    SortedDictionary<string, byte[]> blocks;
    /// <summary>The entity the scene's root became, or a dead one: it has nothing for the game.</summary>
    public Entity Root => root.Count > 0 ? root[0] : default;
    /// <summary>The cells that are in the world, in the order they came.</summary>
    public IReadOnlyList<SceneCell> Active => active;
    /// <summary>
    /// The coarser grounds of the far cells that are in the world, the nearer level first. Where <see cref="Terrain"/> has a tile, or a nearer one
    /// of these, it is not to be drawn: <c>TerrainRenderer.Under</c> is for that. Nothing asks them for heights.
    /// </summary>
    public IReadOnlyList<Terrain> FarGrounds => farGrounds;

    /// <summary>A nearer cell than one of this level, over the nearest one given, is in the world: what is there is not drawn from the far cell.</summary>
    public bool HasNearer(int level, int homeX, int homeZ)
    {
        int factor = scene.FarFactor;
        for (int i = 0; i < level; i++)
        {
            if (shown.Contains(new(homeX, homeZ, i))) return true;
            homeX = (int)Navigation.NavMath.FloorDiv(homeX, factor); homeZ = (int)Navigation.NavMath.FloorDiv(homeZ, factor);
        }
        return false;
    }
    /// <summary>Another number after each cell that came, went or was replaced.</summary>
    public int Revision { get; private set; }
    void Changed() { Revision++; set.Revision++; }

    /// <summary>Settings for a streamer over this scene. A scene of one cell is always near enough.</summary>
    /// <param name="budget">What <see cref="Activate"/> may spend in one update, about the entities spawned.</param>
    /// <param name="far">How near each far level comes; null: each as many times farther as its cells are wider. Levels after the last one given are not loaded.</param>
    public StreamingSettings Streaming(float load, float unload, int budget = 200, (float Load, float Unload)[] far = null)
    {
        const float whole = 1 << 20;
        var list = scene;
        var levels = new StreamingLevel[CellSize > 0 ? 1 + Math.Min(list.Far.Count, far?.Length ?? int.MaxValue) : 1];
        for (int i = 0; i < levels.Length; i++) levels[i] = new(list.SizeOf(i), i == 0 ? load : far?[i - 1].Load ?? load * list.Wide(i), i == 0 ? unload : far?[i - 1].Unload ?? unload * list.Wide(i));
        return CellSize > 0 ? new() { Levels = levels, Origin = new(list.OriginX, list.OriginZ), ActivationBudget = budget }
            : new() { Levels = [new(whole, load, unload)], Origin = new(-whole / 2, -whole / 2), ActivationBudget = budget };
    }

    // ---------------------------------------------------------------- reading, on the workers
    public bool Exists(CellKey key) => scene.HashFor(key) != null;

    public SceneCell Load(CellKey key, CancellationToken cancel)
    {
        var cell = new SceneCell(key);
        cell.Now = ReadContents(BakedScene.FileOf(key), out cell.Hash, key.Level);
        lock (gate) held.Add(cell);
        return cell;
    }

    CellContents ReadContents(string file) => ReadContents(file, out _);

    CellContents ReadContents(string file, out string hash, int level = 0)
    {
        string path = Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
        var bytes = BakedScene.ReadAll(path);
        hash = BakedScene.HashOf(bytes);
        return Ready(BakedCell.Parse(bytes, path, level > 0 && farSettings.Length > 0 ? farSettings[level - 1] : null));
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
            if (collision != null) Solidify(contents);
            // (one by one: those that are held are let go again when the next cannot be read)
            contents.Tiles = new TileSlot[cell.Tiles.Length];
            for (int i = 0; i < cell.Tiles.Length; i++) contents.Tiles[i] = Hold(cell.Tiles[i]);
            return contents;
        }
        catch { LetGo(contents); throw; }
    }

    /// <summary>Puts a cell's collision together from its meshes' shapes.</summary>
    void Solidify(CellContents contents)
    {
        var cell = contents.Cell;
        contents.Parts = new ShapeSlot[cell.Shapes.Length];
        for (int i = 0; i < cell.Shapes.Length; i++) contents.Parts[i] = Hold(cell.Shapes[i]);
        var places = new List<ShapePlace>();
        for (int i = 0; i < cell.Scenery.Length; i++)
        {
            if (cell.ShapeOf[i] < 0 || contents.Parts[cell.ShapeOf[i]].Shape is not { } shape) continue;
            ref readonly var at = ref cell.Scenery[i].At;
            places.Add(new() { Shape = shape, Position = at.Position - cell.Corner, Rotation = at.Rotation, Scale = at.Scale });
            if (places.Count == PreparedShape.MostPlaced) Make();
        }
        if (places.Count > 0) Make();

        void Make()
        {
            contents.Shapes.Add(PreparedShape.Placed(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(places)));
            places.Clear();
        }
    }

    ShapeSlot Hold(string name)
    {
        ShapeSlot slot;
        lock (gate)
        {
            if (!shapes.TryGetValue(name, out slot)) shapes[name] = slot = new ShapeSlot(name);
            slot.Held++;
        }
        try
        {
            lock (slot.Gate)
                if (!slot.Made)
                {
                    string path = Path.Combine(folder, BakedScene.Shapes, name + BakedShape.Ending);
                    slot.Shape = BakedShape.Load(BakedScene.ReadAll(path), path);
                    slot.Made = true;
                }
            return slot;
        }
        catch { LetGo(slot); throw; }
    }

    void LetGo(ShapeSlot slot)
    {
        if (slot == null) return;
        // (made anew by whoever asks next: none has it any more)
        lock (gate) { if (--slot.Held > 0) return; shapes.Remove(slot.Name); }
        slot.Shape?.Dispose();
    }

    TerrainTile ReadTile(int x, int z, out string hash)
    {
        string path = Path.Combine(folder, BakedScene.Terrain, BakedScene.Key(x, z) + BakedTile.Ending);
        var bytes = BakedScene.ReadAll(path);
        hash = BakedScene.HashOf(bytes);
        return BakedTile.Parse(terrainSettings, x, z, bytes, path);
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
                    var tile = ReadTile(at.X, at.Z, out slot.Hash);
                    if (collision != null) { slot.Ground = GroundDetail.Shape(terrainSettings, tile); slot.GroundMade = true; }
                    slot.Tile = tile;
                }
            return slot;
        }
        catch { LetGo(slot); throw; }
    }

    void LetGo(TileSlot slot)
    {
        if (slot == null) return;
        lock (gate) { if (--slot.Held > 0) return; tiles.Remove((slot.X, slot.Z)); }
        slot.Ground?.Dispose();
        slot.Ground = null;
    }

    void LetGo(CellContents contents)
    {
        foreach (var slot in contents.Tiles) LetGo(slot);
        contents.Dispose();
        foreach (var part in contents.Parts) LetGo(part);
        // (what was read and never taken up is read again by the next that needs it)
        lock (gate) foreach (var read in contents.Prefabs) prepared.Remove(read.Key);
    }

    // ---------------------------------------------------------------- in and out of the world
    public int Activate(CellKey key, SceneCell cell)
    {
        Put(cell);
        active.Add(cell);
        shown.Add(key);
        Changed();
        return 1 + cell.Roots.Count + cell.Now.Tiles.Length;
    }

    public void Deactivate(CellKey key, SceneCell cell)
    {
        Take(cell);
        active.Remove(cell);
        shown.Remove(key);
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
        foreach (var shape in cell.Now.Shapes)
        {
            var body = collision.CreateNode("scene");
            body.layer = layer;
            body.position = new(baked.Corner.X, baked.Corner.Y, baked.Corner.Z);
            body.Add(shape);
            cell.Bodies.Add(body);
        }
        // (the bodies have them now)
        cell.Now.Dispose();
        foreach (var slot in cell.Now.Tiles) if (slot.Shown++ == 0) Show(slot);
        ground?.Update();
        foreach (var tile in baked.Ground)
        {
            var key = (cell.Key.Level, tile.X, tile.Z);
            farTiles[key] = farTiles.GetValueOrDefault(key) + 1;
            // (there already from the cell beside it: the same, but when this one was baked anew)
            if (farTiles[key] == 1 || cell.Revision > 0) Add(farGrounds[cell.Key.Level - 1], tile);
        }
        Spawn(cell.Now, cell.Roots);
        cell.InWorld = true;
    }

    void Take(SceneCell cell)
    {
        cell.InWorld = false;
        Delete(cell.Roots);
        foreach (var body in cell.Bodies) body.Dispose();
        cell.Bodies.Clear();
        foreach (var slot in cell.Now.Tiles) if (--slot.Shown == 0) Terrain.Remove(slot.X, slot.Z);
        ground?.Update();
        foreach (var tile in cell.Now.Cell.Ground)
        {
            var key = (cell.Key.Level, tile.X, tile.Z);
            if (--farTiles[key] > 0) continue;
            farTiles.Remove(key);
            farGrounds[cell.Key.Level - 1].Remove(tile.X, tile.Z);
        }
    }

    void Show(TileSlot slot)
    {
        if (slot.GroundMade)
        {
            ground?.Offer(slot.Tile, slot.Ground);
            slot.Ground = null; slot.GroundMade = false;
        }
        Add(Terrain, slot.Tile);
    }

    void Add(Terrain to, TerrainTile tile)
    {
        try { to.Add(tile); }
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
        blocks = contents.Cell.Blocks;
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
                lock (slot.Gate) { slot.Tile = tile; slot.Ground?.Dispose(); slot.Ground = null; slot.GroundMade = false; }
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
            if (change.NoRoot || change.Root != null) { Delete(root); blocks = null; }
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
                if (now.CellSize != scene.CellSize || now.FarFactor != scene.FarFactor || now.Far.Count != scene.Far.Count) { Trace.TraceWarning($"{Scene}: the cell size changed: the game has to be started again"); seen = stamp; return; }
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
                                change.Tiles.Add((slot, ReadTile(slot.X, slot.Z, out slot.Hash)));
                            }
                foreach (var cell in cells)
                {
                    string hash = list.HashFor(cell.Key);
                    if (hash == cell.Hash) continue;
                    if (hash == null) { change.Cells.Add((cell, new CellContents(new BakedCell()))); cell.Hash = null; continue; }
                    // (a bake at work may have written the cell and not yet the list: what counts is what is in the file)
                    var contents = ReadContents(BakedScene.FileOf(cell.Key), out string its, cell.Key.Level);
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
