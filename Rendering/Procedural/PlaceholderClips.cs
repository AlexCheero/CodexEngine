using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Rendering.Procedural;

/// <summary>
/// What a <see cref="ProceduralFigure"/> is made to do to give one clip. All in the figure's space: metres, facing -Z, x to
/// the right. A tool or a game may write its own beside <see cref="PlaceholderClips.All"/>.
/// </summary>
public sealed record PlaceholderClip(string Name, string About)
{
    /// <summary>Starts again at its end: the end is brought to the start whatever the motion.</summary>
    public bool Loop { get; init; }
    /// <summary>Seconds. 0: as long as <see cref="Strides"/> strides take.</summary>
    public float Length { get; init; }
    public int Strides { get; init; } = 1;
    /// <summary>The body goes this fast all the time (m/s): the clip's root motion.</summary>
    public Vector3 Velocity { get; init; }
    /// <summary>Its feet stand on level ground at height 0; off: there is none, and the body floats, falls or hangs.</summary>
    public bool Ground { get; init; } = true;
    /// <summary>The height of the feet at a time (metres), for a jump or a landing; it is not in the clip. Null: 0.</summary>
    public Func<float, float> Height { get; init; }
    /// <summary>What the body does at a time (seconds from the clip's start; below 0 before it, while the figure gets into its stride). Null: stands.</summary>
    public Act Does { get; init; }

    public delegate void Act(ref FigureInput input, float time, FigureRig rig);
}

/// <summary>How <see cref="PlaceholderClips.Make(FigureRig, IEnumerable{PlaceholderClip}, PlaceholderOptions)"/> makes them.</summary>
public sealed class PlaceholderOptions
{
    /// <summary>Frames a second; a stride gives way a little, so that a whole number of them makes it up.</summary>
    public float Rate = 30;
    /// <summary>The gait's numbers; null: the defaults.</summary>
    public GaitTuning Tuning;
    /// <summary>The clips' root motion is used (<see cref="AnimationClip.UseRootMotion"/>). It is in them either way; off, the game moves the body.</summary>
    public bool RootMotion;
}

/// <summary>
/// Stand-ins for clips nobody has made yet: a <see cref="ProceduralFigure"/> plays each on a skeleton and is written down frame
/// by frame, as an <see cref="AnimationSet"/> and a state machine over it that a game runs as it will run the real ones. A clip
/// drawn by hand later takes a placeholder's place by its name. The command <c>codex-placeholders</c> and the editor's
/// PLACEHOLDERS do the same (Docs/ProceduralAnimation.md).
/// </summary>
public static class PlaceholderClips
{
    const float Walk = 1.35f, Run = 4.6f, Sprint = 6.4f, Back = 1.1f, Side = 1.2f, Crouched = 1.1f, Gravity = 9.8f, Leap = 4.5f;
    const float Breath = MathF.Tau / 1.7f, SwimSpeed = 1.2f, SwimCycle = 1 / (.55f + .25f * SwimSpeed / 2.5f);

    static Vector3 Ahead(float speed) => new(0, 0, -speed);

    /// <summary>The clips there are, by name.</summary>
    public static readonly IReadOnlyList<PlaceholderClip> All =
    [
        new("idle", "stands and breathes") { Loop = true, Length = Breath * 2 },
        new("walk", $"walks at {Walk} m/s") { Loop = true, Velocity = Ahead(Walk) },
        new("run", $"runs at {Run} m/s") { Loop = true, Velocity = Ahead(Run) },
        new("sprint", $"runs at {Sprint} m/s") { Loop = true, Velocity = Ahead(Sprint) },
        new("walk_back", $"walks backward at {Back} m/s") { Loop = true, Velocity = Ahead(-Back) },
        new("walk_left", $"steps to its left at {Side} m/s") { Loop = true, Velocity = new(-Side, 0, 0) },
        new("walk_right", $"steps to its right at {Side} m/s") { Loop = true, Velocity = new(Side, 0, 0) },
        new("crouch", "squats on both feet") { Loop = true, Length = Breath, Does = (ref FigureInput p, float _, FigureRig _) => { p.Crouched = true; p.Squat = true; } },
        new("crouch_walk", $"walks crouched at {Crouched} m/s") { Loop = true, Velocity = Ahead(Crouched), Does = (ref FigureInput p, float _, FigureRig _) => p.Crouched = true },
        new("kneel", "down on one knee") { Loop = true, Length = Breath, Does = (ref FigureInput p, float _, FigureRig _) => p.Crouched = true },
        new("jump", "leaves the ground and rises") { Length = Leap / Gravity, Ground = true, Height = t => t <= 0 ? 0 : Leap * t - .5f * Gravity * t * t, Does = (ref FigureInput p, float t, FigureRig _) => p.Grounded = t <= 0 },
        new("fall", "falls, feet down") { Loop = true, Length = 1, Ground = false, Height = t => -6 * t, Does = (ref FigureInput p, float _, FigureRig _) => p.Grounded = false },
        new("land", "comes down and takes it in the knees") { Length = .6f, Height = t => t < 0 ? -6 * t : 0, Does = (ref FigureInput p, float t, FigureRig _) => p.Grounded = t >= 0 },
        new("limp", "walks, favouring the right leg") { Loop = true, Velocity = Ahead(1), Does = (ref FigureInput p, float _, FigureRig _) => p.Limp = 1 },
        new("stagger", "walks, unsteady on its feet") { Loop = true, Strides = 3, Velocity = Ahead(1), Does = (ref FigureInput p, float _, FigureRig _) => p.Unsteady = 1 },
        // (the moment of a punch where the fists are up and the blow is over)
        new("guard", "fists up, the left foot ahead") { Loop = true, Length = Breath, Does = (ref FigureInput p, float _, FigureRig _) => { p.Guard = 1; p.Punch = .445f; } },
        new("punch_left", "a straight left") { Length = .7f, Does = (ref FigureInput p, float t, FigureRig _) => { p.Punch = t; p.PunchHand = 0; } },
        new("punch_right", "a straight right") { Length = .7f, Does = (ref FigureInput p, float t, FigureRig _) => { p.Punch = t; p.PunchHand = 1; } },
        new("use", "the right hand out to something in front, and back")
        {
            Length = 1, Does = (ref FigureInput p, float t, FigureRig rig) =>
            {
                var shoulder = rig.Rig.Rest[rig[FigureBone.RightUpperArm]].Translation;
                p.HandAt1 = shoulder + new Vector3(-.05f, -.2f, -.45f);
                p.HandHold = new(0, Math.Clamp(Math.Min(t, 1 - t) / .35f, 0, 1));
            },
        },
        new("sit", "on a seat, the hands on the thighs") { Loop = true, Length = Breath, Does = (ref FigureInput p, float _, FigureRig rig) => Seat(ref p, rig, new(.13f, .16f, -.3f), 0) },
        new("drive", "on a seat, the hands at a wheel") { Loop = true, Length = Breath, Does = (ref FigureInput p, float _, FigureRig rig) => Seat(ref p, rig, new(.17f, .34f, -.42f), -.25f) },
        new("hands_up", "gives up, the hands beside the head") { Loop = true, Length = Breath, Does = (ref FigureInput p, float _, FigureRig _) => p.HandsUp = 1 },
        new("hands_behind", "the hands behind the back, crossed at the wrists") { Loop = true, Length = Breath, Does = (ref FigureInput p, float _, FigureRig _) => p.HandsBehind = 1 },
        new("hang", "hangs from an edge in front, the feet on the wall")
        {
            Loop = true, Length = 1, Ground = false, Does = (ref FigureInput p, float _, FigureRig rig) =>
            {
                float edge = Over(rig, .6f);
                p.Grounded = false;
                p.HandAt0 = new(-.23f, edge, -.4f); p.HandAt1 = new(.23f, edge, -.4f); p.HandHold = Vector2.One;
                p.FootAt0 = new(-.12f, .3f, -.34f); p.FootAt1 = new(.14f, .55f, -.34f); p.FootHold = new(.6f, .6f);
            },
        },
        new("climb", "up a ladder in front, on the spot")
        {
            Loop = true, Length = 1, Ground = false, Does = (ref FigureInput p, float t, FigureRig rig) =>
            {
                float rung = Over(rig, .16f), left = MathF.Sin(t * MathF.Tau);
                p.HandAt0 = new(-.2f, rung + .16f * left, -.32f); p.HandAt1 = new(.2f, rung - .16f * left, -.32f); p.HandHold = Vector2.One;
                p.FootAt0 = new(-.13f, .12f + .14f * Math.Max(0, -left), -.27f); p.FootAt1 = new(.13f, .12f + .14f * Math.Max(0, left), -.27f); p.FootHold = Vector2.One;
            },
        },
        new("swim", $"crawls at {SwimSpeed} m/s, the water a metre and a half over the body's own place") { Loop = true, Length = SwimCycle, Ground = false, Velocity = Ahead(SwimSpeed), Does = (ref FigureInput p, float _, FigureRig _) => p.Swim = 1 },
        new("freefall", "falls with the arms spread, upright: lay the body on its face") { Loop = true, Length = 1, Ground = false, Height = t => -6 * t, Does = (ref FigureInput p, float _, FigureRig _) => { p.Grounded = false; p.Spread = 1; } },
        new("parachute", "under a canopy, the hands on its toggles") { Loop = true, Length = 1, Ground = false, Does = (ref FigureInput p, float _, FigureRig _) => { p.Grounded = false; p.Hang = 1; } },
    ];

    /// <summary>A height over the shoulders at rest.</summary>
    static float Over(FigureRig rig, float shoulders) => rig.Rig.Rest[rig[FigureBone.LeftUpperArm]].M42 + shoulders;

    static void Seat(ref FigureInput p, FigureRig rig, Vector3 hand, float lean)
    {
        // (a chair as high as the shins are long, the feet flat under the knees)
        float hips = rig.Rig.Ik.Legs[0].LowerLength + rig.Rig.Rest[rig[FigureBone.LeftFoot]].M42 + .04f, thigh = rig.Rig.Ik.Legs[0].UpperLength;
        p.Seated = true; p.Ride = 1; p.Wheel = true; p.RideLean = lean;
        p.RideHips = new(0, hips, 0);
        p.RideHand = hand + p.RideHips;
        p.RideFoot = new(.12f, rig.Rig.Rest[rig[FigureBone.LeftFoot]].M42, -thigh * .92f - (lean < 0 ? .15f : 0));
    }

    /// <summary>The clip of <see cref="All"/> by this name.</summary>
    public static PlaceholderClip Find(string name) =>
        All.FirstOrDefault(c => c.Name == name) ?? throw new KeyNotFoundException($"There is no placeholder {name}: there are {string.Join(", ", All.Select(c => c.Name))}");

    /// <summary>All of them for a skeleton whose bones' names tell which is which (else give a <see cref="FigureRig"/> that is told).</summary>
    public static AnimationSet Make(Skeleton skeleton, PlaceholderOptions options = null) => Make(new FigureRig(skeleton), All, options);

    /// <summary>These clips for a body, in a set of their own.</summary>
    public static AnimationSet Make(FigureRig rig, IEnumerable<PlaceholderClip> clips, PlaceholderOptions options = null)
    {
        var set = new AnimationSet(rig.Skeleton);
        foreach (var clip in clips) set.Clips.Add(Make(rig, clip, options));
        return set;
    }

    /// <summary>One clip for a body.</summary>
    public static AnimationClip Make(FigureRig rig, PlaceholderClip clip, PlaceholderOptions options = null)
    {
        options ??= new();
        if (!(options.Rate is >= 1 and <= 240)) throw new ArgumentException($"{options.Rate} frames a second: it is 1 to 240");
        var figure = new ProceduralFigure { Tuning = options.Tuning ?? GaitTuning.Default };
        if (clip.Ground) figure.Probe = Level;
        var gait = new BodyGait();
        bool strides = clip.Length <= 0;
        float speed = clip.Velocity.Length();
        if (strides && !(clip.Loop && speed > 0)) throw new ArgumentException($"{clip.Name} needs a Length: only a loop that goes somewhere is as long as its strides");

        // Until it is in its stride: the springs at rest, the speed its own.
        const float Settle = 4;
        double time = 0;
        Vector3 at = default;
        float began = -Settle;
        void Step(float dt)
        {
            time += dt;
            float t = began + (float)time;
            at += clip.Velocity * dt;
            var input = new FigureInput { Feet = at + new Vector3(0, clip.Height?.Invoke(t) ?? 0, 0), Grounded = true, Life = 1, Punch = -1 };
            clip.Does?.Invoke(ref input, t, rig);
            figure.Observe(ref gait, input, time);
            figure.Pose(rig.Rig, ref gait, input, (float)time);
        }
        const int Warm = 480;
        for (int i = 0; i < Warm; i++) Step(Settle / Warm);
        float length = clip.Length;
        if (strides)
        {
            // The stride from its start, so that every gait's clip begins on the same foot and they blend in step.
            float stride = gait.StrideLength / speed;
            Step(Math.Max(1e-4f, (1 - gait.Stride) * stride));
            for (int i = 0; i < 480; i++) Step(stride * 2 / 480);
            length = stride * clip.Strides;
        }
        // (what comes before is over: the clip's own clock is 0 now)
        began = -(float)time;
        int frames = Math.Max(1, (int)MathF.Round(length * options.Rate));
        float rate = frames / length;
        // A loop runs on past its end, and its start is blended out of that.
        int over = clip.Loop ? Math.Max(1, Math.Min(frames / 3, (int)options.Rate)) : 0;
        const int Within = 4;
        var taken = new Pose[frames + 1 + over];
        var steps = new List<AnimationEvent>();
        bool left = gait.Left.Planted, right = gait.Right.Planted;
        for (int f = 0; f < taken.Length; f++)
        {
            if (f > 0)
                for (int i = 0; i < Within; i++)
                {
                    Step(1 / rate / Within);
                    float t = (f - 1 + (i + 1f) / Within) / rate;
                    if (gait.Left.Planted && !left) Down("left", t);
                    if (gait.Right.Planted && !right) Down("right", t);
                    left = gait.Left.Planted; right = gait.Right.Planted;
                }
            taken[f] = new Pose(rig.Skeleton);
            rig.Apply(figure.Bones.AsSpan(0, rig.Skeleton.Count), taken[f]);
        }
        void Down(string foot, float t) { if (t <= length + 1e-4f) steps.Add(new() { Name = "step", Time = Math.Min(t, length), Text = foot }); }
        for (int f = 0; f < over; f++)
        {
            // Eased, so that neither end of the blend shows as a jerk.
            var end = new Pose(rig.Skeleton);
            end.CopyFrom(taken[frames + f]);
            end.Blend(taken[f], MathHelper.SmoothStep(0, 1, f / (float)over));
            taken[f] = end;
        }
        if (clip.Loop) taken[frames] = taken[0];

        var builder = new AnimationClipBuilder(clip.Name, rig.Skeleton.Count, frames + 1, rate) { Loop = clip.Loop };
        for (int f = 0; f <= frames; f++)
            for (int b = 0; b < rig.Skeleton.Count; b++) if (rig.Moves(b)) builder.Set(f, b, taken[f][b]);
        builder.Events.AddRange(steps);
        if (speed > 0)
        {
            var velocity = Vector3.TransformNormal(clip.Velocity, rig.FromFigure).ToNumerics();
            var root = new RigidMotion[frames + 1];
            for (int f = 0; f <= frames; f++) root[f] = new(N.Quaternion.Identity, velocity * (f / rate));
            builder.SetRoot(root);
        }
        var made = builder.Build();
        made.UseRootMotion = options.RootMotion;
        return made;
    }

    static bool Level(Vector3 point, float above, float below, out Vector3 hit, out Vector3 normal)
    {
        hit = new(point.X, 0, point.Z); normal = Vector3.Up;
        return point.Y + above >= 0 && point.Y - below <= 0;
    }

    /// <summary>
    /// A state machine over the clips of a set that are there by the placeholders' names: <c>Speed</c> (the skeleton's units a second)
    /// blends standing, walking and running; <c>Crouched</c> and <c>Airborne</c> go to those states and back, a <c>Jump</c> leaps first.
    /// Something to start from in the editor.
    /// </summary>
    /// <param name="key">The set's name for <see cref="AnimatorFile.Set"/>: its file without the ending, from the library's folder.</param>
    /// <param name="scale"><see cref="FigureRig.Scale"/> of the skeleton.</param>
    public static AnimatorFile Machine(AnimationSet set, string key, float scale = 1)
    {
        var layer = new AnimatorLayer { Name = "Base" };
        var file = new AnimatorFile { Note = "Made for placeholder clips", Set = key, Layers = { layer } };
        bool Has(string clip) => set.IndexOf(clip) >= 0;
        void Parameter(string name, ParameterKind kind) { if (!file.Parameters.Exists(p => p.Name == name)) file.Parameters.Add(new() { Name = name, Kind = kind }); }
        bool State(string name, params (string Clip, float Speed)[] children)
        {
            var there = children.Where(c => Has(c.Clip)).ToArray();
            if (there.Length == 0) return false;
            var motion = new AnimatorMotion { Clip = there[0].Clip };
            if (there.Length > 1)
            {
                Parameter("Speed", ParameterKind.Float);
                motion = new() { Kind = MotionKind.Blend1D, X = "Speed" };
                foreach (var (clip, speed) in there) motion.Children.Add(new() { At = new(speed / scale, 0), Motion = new() { Clip = clip } });
            }
            layer.States.Add(new() { Name = name, Motion = motion, At = new(260 * (layer.States.Count % 3), 120 * (layer.States.Count / 3)) });
            return true;
        }
        void Goes(string from, string to, float duration, float exit = -1, params (string Parameter, TestKind Is)[] when) =>
            layer.Transitions.Add(new() { From = from, To = to, Duration = duration, ExitTime = exit, When = when.Select(w => new AnimatorTest { Parameter = w.Parameter, Is = w.Is }).ToList() });

        if (!State("Move", ("idle", 0), ("walk", Walk), ("run", Run), ("sprint", Sprint)))
        {
            if (set.Clips.FirstOrDefault(c => !c.Additive) is not { } any) throw new InvalidDataException("The set has no clips to make a state of");
            layer.States.Add(new() { Name = any.Name, Motion = new() { Clip = any.Name } });
            return file;
        }
        if (State("Crouch", ("crouch", 0), ("crouch_walk", Crouched)))
        {
            Parameter("Crouched", ParameterKind.Bool);
            Goes("Move", "Crouch", .2f, -1, ("Crouched", TestKind.True));
            Goes("Crouch", "Move", .2f, -1, ("Crouched", TestKind.False));
        }
        if (State("Fall", ("fall", 0)))
        {
            Parameter("Airborne", ParameterKind.Bool);
            bool jump = State("Jump", ("jump", 0)), land = State("Land", ("land", 0));
            if (jump)
            {
                Parameter("Jump", ParameterKind.Trigger);
                Goes("*", "Jump", .08f, -1, ("Jump", TestKind.True));
                Goes("Jump", "Fall", .15f, .9f);
            }
            foreach (string ground in new[] { "Move", "Crouch", "Land" })
                if (layer.States.Exists(s => s.Name == ground)) Goes(ground, "Fall", .15f, -1, ("Airborne", TestKind.True));
            Goes("Fall", land ? "Land" : "Move", .08f, -1, ("Airborne", TestKind.False));
            if (land) Goes("Land", "Move", .2f, .7f);
        }
        return file;
    }
}
