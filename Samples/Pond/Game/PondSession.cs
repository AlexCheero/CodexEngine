using System.Numerics;
using CodexECS;
using CodexEngine.Dynamics;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Saves;
using CodexEngine.Streaming;
using CodexEngine.Waters;
using Solid = CodexEngine.Runtime.Vector3;
using Vector3 = System.Numerics.Vector3;
using Quaternion = System.Numerics.Quaternion;

namespace PondSample;

/// <summary>
/// One game: the world with its services, the scene that is loaded into it and the pipeline that ticks it. No window, no picture
/// and no sound in it; the client reads <see cref="World"/>, writes the <see cref="WalkerInput"/> and calls <see cref="Tick"/>.
/// </summary>
public sealed class PondSession : IDisposable
{
    public const float TickSeconds = 1 / 60f;
    const uint Magic = 0x444e4f50; // "POND"
    const int SaveVersion = 1;

    public readonly EcsWorld World = new();
    public readonly ComponentCatalog Components = new(typeof(PondSession).Assembly);
    public readonly PrefabLibrary Prefabs;
    public readonly PipelineHost Host;
    public readonly CollisionWorld Physics;
    public readonly SceneCells Scene;
    readonly WorldStreamer<SceneCell> streamer;
    readonly EcsFilter walkers, things, balls, starts, bodies;
    readonly SaveCodecs codecs = new(null, typeof(PondSession).Assembly);
    readonly List<int> ids = new();
    readonly int clock;

    /// <param name="content">The game's content folder.</param>
    /// <param name="scene">A scene that was baked (Content/Baked/Scenes).</param>
    public PondSession(string content, string scene = "pond")
    {
        // The services first: systems take them as they are made.
        Prefabs = new PrefabLibrary(Path.Combine(content, "Prefabs"), Components);
        Physics = new CollisionWorld(new(Layers.World, Layers.Things), new(Layers.Things, Layers.Things), new(Layers.World, Layers.Walker), new(Layers.Things, Layers.Walker));
        var water = new WaterField();
        var heights = new WaterHeights();
        heights.Set("Pond", (x, z) => water.Count > 0 ? water.Above(water[0].Entity, x, z) : 0);
        World.SetService(Prefabs);
        World.SetService(Physics);
        World.SetService(water);
        World.SetService(heights);

        walkers = World.Filter().With<Walker>().Build(gateSystem: false);
        things = World.Filter().With<PhysicsBody>().With<FromScene>().Build(gateSystem: false);
        balls = World.Filter().With<Thrown>().Build(gateSystem: false);
        starts = World.Filter().With<SpawnPoint>().With<WorldTransform>().Build(gateSystem: false);
        bodies = World.Filter().With<BodyRef>().With<WorldTransform>().Build(gateSystem: false);

        Host = new PipelineHost(World, PipelineAsset.Load(Path.Combine(content, "Pipelines", "pond.pipeline.json")));
        Host.Start();
        clock = World.Create();

        // A small scene has one cell: it is loaded whole, before the first tick. A large one calls Update as the walker goes.
        Scene = new SceneCells(Path.Combine(content, "Baked", "Scenes", scene.Replace('/', Path.DirectorySeparatorChar)), World, Prefabs, Physics, Layers.World);
        streamer = new WorldStreamer<SceneCell>(Scene, Scene.Streaming(load: 200, unload: 260));
        if (!streamer.Preload(default, TimeSpan.FromSeconds(30))) throw new TimeoutException($"the scene {scene} did not load");
        PutWalker();
    }

    /// <summary>The walker's entity, or 0. Looked up each time: a load or a reload may have made another.</summary>
    public int Walker
    {
        get { foreach (int id in walkers) return id; return 0; }
    }

    /// <summary>One step of <see cref="TickSeconds"/>. The presses in the walker's input are over after it.</summary>
    public void Tick()
    {
        World.Add(clock, new PhysicsStepRequest { Dt = TickSeconds, Substeps = 1 });
        Host.Tick(ESystemCategory.FixedUpdate);
        Host.Tick(ESystemCategory.LateFixedUpdate);
        foreach (int id in walkers)
        {
            ref var input = ref World.Get<WalkerInput>(id);
            input.Jump = input.Use = input.Throw = false;
        }
    }

    /// <summary>Puts the walker where the scene's <see cref="SpawnPoint"/> is, or at a place given.</summary>
    public void PutWalker(Vector3? at = null, float yaw = 0)
    {
        var feet = at ?? default;
        if (at == null)
            foreach (int id in starts)
            {
                ref readonly var start = ref World.Get<WorldTransform>(id);
                var ahead = Vector3.Transform(-Vector3.UnitZ, start.Rotation);
                feet = start.Position; yaw = MathF.Atan2(-ahead.X, -ahead.Z);
                break;
            }
        // (a little above the ground, to come down on it)
        feet.Y += .1f;
        int walker = Walker;
        if (walker == 0) walker = Prefabs.Spawn(World, "Walker");
        ref var who = ref World.Get<Walker>(walker);
        who.Yaw = yaw; who.Pitch = 0; who.Rise = 0;
        Transforms.Set(World, walker, new LocalTransform { Position = feet, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), Scale = 1 });
        if (World.Have<WalkerBody>(walker)) World.Get<WalkerBody>(walker).Motor.Teleport(Solid.FromNumerics(feet));
    }

    // ---------------------------------------------------------------- saves

    /// <summary>Writes the walker, every loose thing of the scene and the thrown balls.</summary>
    public void Save(string path)
    {
        var body = new SaveWriter(codecs);
        ids.Clear();
        foreach (int id in walkers) ids.Add(id);
        Records(body);
        ids.Clear();
        foreach (int id in things) ids.Add(id);
        Records(body);
        ids.Clear();
        foreach (int id in balls) ids.Add(id);
        Records(body);
        double seconds = World.Service<WaterField>().Seconds;
        SaveSlot.Write(path, SaveFile.Write(World, codecs, Magic, SaveVersion, w => { w.Write(Scene.Scene); w.Write(seconds); }, body, []));
    }

    void Records(SaveWriter body)
    {
        body.Out.Write(ids.Count);
        foreach (int id in ids)
        {
            var place = new ThingPlace { Rotation = Quaternion.Identity };
            if (World.Have<BodyRef>(id) && World.Get<BodyRef>(id) is { IsLive: true, Body: var solid })
            {
                var node = solid.Collider.transform;
                place = new() { Position = node.position.ToNumerics(), Rotation = node.rotation.ToNumerics(), Velocity = solid.LinearVelocity.ToNumerics(), Turning = solid.AngularVelocity.ToNumerics() };
            }
            else if (World.Have<LocalTransform>(id)) { place.Position = World.Get<LocalTransform>(id).Position; place.Rotation = World.Get<LocalTransform>(id).Rotation; }
            uint number = World.Have<FromScene>(id) ? unchecked((uint)World.Get<FromScene>(id).StableId) : 0;
            body.Record(World, id, codecs.All, number, in place);
        }
    }

    /// <summary>Puts the world as a save has it. The answer says why it could not, and then nothing was changed; null: it is done.</summary>
    public string Load(string path)
    {
        if (!File.Exists(path)) return "there is no save yet";
        string scene = null;
        double seconds = 0;
        List<SaveRecord> who = new(), loose = new(), thrown = new();
        if (!SaveFile.Parse(File.ReadAllBytes(path), codecs, Magic, SaveVersion, r => { scene = r.ReadString(); seconds = r.ReadDouble(); },
                (_, r) => { Read(r, who); Read(r, loose); Read(r, thrown); }, out var file, out string why)) return why;
        if (scene != Scene.Scene) return $"it was saved in the scene {scene}";

        World.Service<WaterField>().Seconds = seconds;
        ids.Clear();
        foreach (int id in balls) ids.Add(id);
        foreach (int id in ids) World.Delete(id);
        ids.Clear();
        var byNumber = new Dictionary<uint, int>();
        foreach (int id in things) byNumber[unchecked((uint)World.Get<FromScene>(id).StableId)] = id;
        foreach (var record in loose) if (byNumber.TryGetValue(record.Number, out int id)) Put(file, record, id);
        foreach (var record in thrown) Put(file, record, Prefabs.Spawn(World, "Ball"));
        if (who.Count > 0 && Walker is not 0 and var walker) Put(file, who[0], walker);
        return null;

        static void Read(SaveReader r, List<SaveRecord> into) { for (int i = 0, n = r.Count(); i < n; i++) into.Add(r.Record()); }
    }

    void Put(SaveFile file, SaveRecord record, int id)
    {
        var placed = codecs.Of<ThingPlace>();
        file.Apply(World, record, id, skip: codec => codec == placed);
        if (!file.Find(record, out ThingPlace place)) return;
        if (World.Have<WalkerBody>(id)) World.Get<WalkerBody>(id).Motor.Teleport(Solid.FromNumerics(place.Position));
        if (World.Have<BodyRef>(id) && World.Get<BodyRef>(id) is { IsLive: true, Body: var solid })
            solid.Teleport(Solid.FromNumerics(place.Position), CodexEngine.Runtime.Quaternion.FromNumerics(place.Rotation), Solid.FromNumerics(place.Velocity), Solid.FromNumerics(place.Turning));
        else if (World.Have<BodyRef>(id) || World.Have<PhysicsBody>(id)) World.GetOrAddComponent<Launch>(id).Velocity = place.Velocity;
        Transforms.Set(World, id, new LocalTransform { Position = place.Position, Rotation = place.Rotation, Scale = 1 });
    }

    /// <summary>After components were put back from elsewhere (the editor's RELOAD): the solver's bodies go to where their entities stand.</summary>
    public void BodiesFollow()
    {
        Host.Tick(ESystemCategory.LateFixedUpdate);
        foreach (int id in bodies)
        {
            if (World.Get<BodyRef>(id) is not { IsLive: true, Body: var solid }) continue;
            ref readonly var place = ref World.Get<WorldTransform>(id);
            solid.Teleport(Solid.FromNumerics(place.Position), CodexEngine.Runtime.Quaternion.FromNumerics(place.Rotation), Solid.zero, Solid.zero);
        }
    }

    public void Dispose()
    {
        streamer?.Dispose();
        Scene?.Dispose();
        Host?.Dispose();
        ids.Clear();
        // (motors and bodies go with their entities, before the world they are in)
        foreach (int id in walkers) ids.Add(id);
        foreach (int id in bodies) ids.Add(id);
        foreach (int id in ids) World.Delete(id);
        Physics?.Dispose();
    }
}
