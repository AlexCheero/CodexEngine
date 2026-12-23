using CodexECS;
using CodexEngine.Timelines;

namespace CodexEngine.Runtime.Animation;

using System.Numerics;

/// <summary>The time the animations move on by at the next tick, seconds: a service the game sets before it.</summary>
public sealed class AnimationClock { public float Delta; }

/// <summary>Order mark: this tick's poses, animation events and root motion are made.</summary>
public struct PosesCurrent { }

/// <summary>An animated entity's pose. Its arrays are the service's: do not keep them past the entity.</summary>
public sealed class AnimatedPose
{
    public AnimatorProgram Program { get; internal set; }
    /// <summary>The bones in their parents' spaces as the clips have them (what IK did is in <see cref="Model"/> only).</summary>
    public readonly Pose Local;
    /// <summary>The bones in model space, now and at the tick before (for motion vectors and drawing between ticks).</summary>
    public Matrix4x4[] Model { get; private set; }
    public Matrix4x4[] Previous { get; private set; }
    internal readonly Pose[] Kept = new Pose[AnimatorProgram.MaxLayers];
    internal Entity Owner;
    /// <summary>A pose has been made since the entity got it.</summary>
    public bool Made { get; internal set; }

    internal AnimatedPose(int bones) { Local = new Pose(bones); Model = new Matrix4x4[bones]; Previous = new Matrix4x4[bones]; }

    internal void Take(AnimatorProgram program, Entity owner)
    {
        Program = program; Owner = owner; Made = false;
        for (int l = 0; l < program.LayerCount; l++) if (program.Layers[l].Interrupts) Kept[l] ??= new Pose(Local.Count);
    }

    internal void Turn() => (Model, Previous) = (Previous, Model);
}

/// <summary>
/// The poses of a world's animated entities, by entity: a service, filled by <see cref="AnimatorSystem"/>. What an entity leaves
/// behind is used for the next.
/// </summary>
public sealed class AnimatedPoses
{
    AnimatedPose[] byId = [];
    readonly List<int> held = new();
    readonly List<AnimatedPose> free = new();

    /// <summary>An entity's pose, or null when it has none yet.</summary>
    public AnimatedPose Of(Entity entity) => At((int)(uint)entity.Val) is { } pose && pose.Owner.Equals(entity) ? pose : null;
    internal AnimatedPose At(int id) => id < byId.Length ? byId[id] : null;

    internal void Give(int id, Entity entity, AnimatorProgram program)
    {
        if (id >= byId.Length) Array.Resize(ref byId, Math.Max(id + 1, byId.Length * 2));
        ref var pose = ref byId[id];
        if (pose == null) held.Add(id);
        else if (pose.Local.Count != program.Skeleton.Count) { free.Add(pose); pose = null; }
        if (pose == null)
        {
            for (int i = free.Count - 1; i >= 0 && pose == null; i--)
                if (free[i].Local.Count == program.Skeleton.Count) { pose = free[i]; free[i] = free[^1]; free.RemoveAt(free.Count - 1); }
            pose ??= new AnimatedPose(program.Skeleton.Count);
        }
        pose.Take(program, entity);
    }

    /// <summary>Takes back the poses of entities that are gone or no longer animated.</summary>
    internal void Sweep(EcsWorld world, ComponentsPool<Animator> animators)
    {
        for (int i = held.Count - 1; i >= 0; i--)
        {
            int id = held[i];
            var pose = byId[id];
            if (world.IsEntityValid(pose.Owner) && animators.Has(id)) continue;
            pose.Owner = default;
            free.Add(pose); byId[id] = null;
            held[i] = held[^1]; held.RemoveAt(held.Count - 1);
        }
    }
}

/// <summary>
/// Moves every <see cref="Animator"/> on by the <see cref="AnimationClock"/> and makes its pose, a batch of entities at a time on
/// the job threads. Needs the services <see cref="AnimatorLibrary"/>, <see cref="AnimatedPoses"/> and the clock. Goes after what sets the
/// parameters and before what reads the poses, events and root motion. A <see cref="TimelineAnimation"/> on the entity goes over the pose.
/// </summary>
[System(ESystemCategory.Update)]
public sealed class AnimatorSystem : EcsBatchSystem
{
    readonly AnimatorLibrary library;
    readonly AnimatedPoses poses;
    readonly AnimationClock clock;
    readonly EcsFilter bodies;
    readonly ComponentsPool<Animator> animators;
    readonly ComponentsPool<AnimatorEvents> events;
    readonly ComponentsPool<RootMotion> roots;
    readonly ComponentsPool<AnimatorIk> iks;
    readonly ComponentsPool<TimelineAnimation> tracks;
    [ThreadStatic] static AnimatorRun run;

    public AnimatorSystem(EcsWorld world)
    {
        library = world.Service<AnimatorLibrary>(); poses = world.Service<AnimatedPoses>(); clock = world.Service<AnimationClock>();
        bodies = world.Filter().With<Animator>().Build();
        animators = world.GetComponentsPool<Animator>(); events = world.GetComponentsPool<AnimatorEvents>();
        roots = world.GetComponentsPool<RootMotion>(); iks = world.GetComponentsPool<AnimatorIk>();
        tracks = world.GetComponentsPool<TimelineAnimation>();
        Order().Makes<PosesCurrent>();
    }

    public override EcsFilter Entities => bodies;
    public override int PagesPerBatch => 1;

    public override bool Begin(EcsWorld world)
    {
        poses.Sweep(world, animators);
        foreach (int id in bodies)
        {
            ref var a = ref animators[id];
            if (a.Controller.IsEmpty) { a.Values.Running = 0; continue; }
            int number = library.Find(a.Controller);
            var program = library[number];
            var pose = poses.At(id);
            var entity = world.GetById(id);
            if (a.Values.Running != number + 1 || pose == null || !pose.Owner.Equals(entity))
            {
                // Parameters set before the first tick are kept: whoever made the entity gave them. (0 reads as not set.)
                var given = a.Values.Running == 0 ? a.Values.Parameters : default;
                AnimatorRun.Start(program, ref a.Values.Parameters, ref a.Values.Layers);
                for (int i = 0; i < program.Defaults.Length; i++) if (given[i] != 0) a.Values.Parameters[i] = given[i];
                a.Values.Running = number + 1;
                poses.Give(id, entity, program);
            }
            else if (pose.Program != program) poses.Give(id, entity, program);
        }
        return true;
    }

    public override void Run(EcsFilter.Batch batch, EntityCommandBuffer commands)
    {
        var runner = run ??= new AnimatorRun();
        foreach (int id in batch)
        {
            ref var a = ref animators[id];
            var pose = poses.At(id);
            if (a.Values.Running == 0 || pose == null) continue;
            var program = pose.Program;
            var fired = default(FiredEvents);
            int count = runner.Advance(program, ref a.Values.Parameters, ref a.Values.Layers, clock.Delta * a.Speed, pose.Kept, ref fired, out var root);
            if (events.Has(id)) { ref var e = ref events[id]; e.Count = Math.Min(count, 8); e.Missed = count - e.Count; e.List = fired; }
            if (roots.Has(id)) { ref var r = ref roots[id]; r.Move = root.Move; r.Turn = root.Turn; }
            if (!a.Posed) { pose.Made = false; continue; }
            pose.Turn();
            runner.Evaluate(program, ref a.Values.Parameters, ref a.Values.Layers, pose.Kept, pose.Local);
            if (tracks.Has(id)) runner.Overlay(program.Set, in tracks[id], pose.Local);
            pose.Local.ToModel(program.Skeleton.Parents, pose.Model);
            if (iks.Has(id)) Reach(program, pose.Model, iks[id]);
            // (its first pose has none before it: it did not move)
            if (!pose.Made) { pose.Model.AsSpan().CopyTo(pose.Previous); pose.Made = true; }
        }
    }

    /// <summary>The controller's limbs and look put where an <see cref="AnimatorIk"/> says; also for a pose made outside the system.</summary>
    public static void Reach(AnimatorProgram program, Span<Matrix4x4> model, in AnimatorIk ik)
    {
        if (ik.LookWeight > 0 && program.Look.Length > 0)
        {
            int eye = program.Look[^1].Bone;
            var forward = System.Numerics.Vector3.TransformNormal(program.LookForward, program.Skeleton.RestInverse[eye]);
            AimIk.Solve(program.Skeleton, model, program.Look, forward, ik.Look, ik.LookWeight, program.LookLimit);
        }
        for (int i = 0; i < program.Limbs.Length; i++)
        {
            ref readonly var goal = ref ik.Limbs[i];
            if (goal.Weight <= 0 && goal.TurnWeight <= 0) continue;
            ref readonly var limb = ref program.Limbs[i];
            TwoBoneIk.Solve(program.Skeleton, model, limb.Upper, limb.Lower, limb.End, goal.Position, goal.Rotation,
                goal.Pole != System.Numerics.Vector3.Zero ? goal.Pole : limb.Pole, goal.Weight, goal.TurnWeight);
        }
    }
}
