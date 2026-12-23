using CodexECS;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Streaming;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace CodexGame;

/// <summary>
/// One game: the world with its services, the scene in it and the pipeline that ticks it. No window and no picture: the client reads
/// <see cref="World"/>, writes the <see cref="PlayerInput"/> and calls <see cref="Tick"/>.
/// </summary>
public sealed class GameSession : IDisposable
{
    public const float TickSeconds = 1 / 60f;

    public readonly EcsWorld World = new();
    public readonly ComponentCatalog Components = new(typeof(GameSession).Assembly);
    public readonly PrefabLibrary Prefabs;
    public readonly PipelineHost Host;
    public readonly CollisionWorld Physics;
    readonly SceneCells scene;
    readonly WorldStreamer<SceneCell> streamer;
    readonly EcsFilter players, starts;
    readonly int clock;

    /// <param name="content">The content folder.</param>
    /// <param name="name">A scene under Content/Scenes, as the build baked it.</param>
    public GameSession(string content, string name)
    {
        // The services first: systems take them as they are made.
        World.SetService(Prefabs = new PrefabLibrary(Path.Combine(content, "Prefabs"), Components));
        World.SetService(Physics = new CollisionWorld(new(Layers.World, Layers.Things), new(Layers.Things, Layers.Things), new(Layers.World, Layers.Player), new(Layers.Things, Layers.Player)));
        players = World.Filter().With<Player>().Build(gateSystem: false);
        starts = World.Filter().With<SpawnPoint>().With<WorldTransform>().Build(gateSystem: false);
        Host = new PipelineHost(World, PipelineAsset.Load(Path.Combine(content, "Pipelines", "game.pipeline.json")));
        Host.Start();
        clock = World.Create();

        // All of a small scene at once. For a large one: a SceneGrid on the scene's root, and streamer.Update(place, velocity) every frame.
        scene = new SceneCells(Path.Combine(content, "Baked", "Scenes", name.Replace('/', Path.DirectorySeparatorChar)), World, Prefabs, Physics, Layers.World);
        streamer = new WorldStreamer<SceneCell>(scene, scene.Streaming(load: 200, unload: 260));
        if (!streamer.Preload(default, TimeSpan.FromSeconds(30))) throw new TimeoutException($"the scene {name} did not load");
        PutPlayer();
    }

    /// <summary>The player's entity, or 0. Looked up, not kept: a reload from the editor makes another.</summary>
    public int Player
    {
        get { foreach (int id in players) return id; return 0; }
    }

    /// <summary>Puts the player at a place, or where the scene's <see cref="SpawnPoint"/> is.</summary>
    public void PutPlayer(Vector3? at = null, float yaw = 0)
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
        feet.Y += .1f;
        int player = Player;
        if (player == 0) player = Prefabs.Spawn(World, "Player");
        ref var who = ref World.Get<Player>(player);
        who.Yaw = yaw; who.Pitch = 0; who.Rise = 0;
        Transforms.Set(World, player, new LocalTransform { Position = feet, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), Scale = 1 });
        if (World.Have<PlayerBody>(player)) World.Get<PlayerBody>(player).Motor.Teleport(CodexEngine.Runtime.Vector3.FromNumerics(feet));
    }

    /// <summary>One step of <see cref="TickSeconds"/>.</summary>
    public void Tick()
    {
        World.Add(clock, new PhysicsStepRequest { Dt = TickSeconds, Substeps = 1 });
        Host.Tick(ESystemCategory.FixedUpdate);
        Host.Tick(ESystemCategory.LateFixedUpdate);
    }

    public void Dispose()
    {
        streamer.Dispose(); scene.Dispose(); Host.Dispose();
        if (Player is not 0 and var player) World.Delete(player);
        Physics.Dispose();
    }
}
