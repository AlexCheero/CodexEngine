using System.Numerics;
using CodexECS;
using CodexEngine.Runtime.Animation;

namespace CodexEngine.Tests;

/// <summary>What the animation tests share: a small upright body of hips, spine, head, two legs and an arm.</summary>
static class AnimationBody
{
    public static Skeleton Make(float size = 1, Quaternion? arm = null)
    {
        string[] names = ["root", "hips", "spine", "head", "thigh", "shin", "foot", "upperarm", "forearm", "hand"];
        int[] parents = [-1, 0, 1, 2, 1, 4, 5, 2, 7, 8];
        BoneTransform At(float x, float y, float z) => new(Quaternion.Identity, new Vector3(x, y, z) * size);
        BoneTransform[] rest = [At(0, 0, 0), At(0, 1, 0), At(0, .3f, 0), At(0, .3f, 0), At(.1f, 0, 0), At(0, -.5f, .01f), At(0, -.45f, -.01f), At(.2f, .2f, 0), At(.3f, 0, .01f), At(.25f, 0, -.01f)];
        if (arm is { } turn) rest[7].Rotation = turn;
        return new Skeleton(names, parents, rest);
    }

    /// <summary>A second of the thigh swinging and the hips going forward at <paramref name="speed"/>.</summary>
    public static AnimationClip Walk(Skeleton body, string name, float speed, bool loop = true, float swing = .6f)
    {
        var build = new AnimationClipBuilder(name, body.Count, 31, 30) { Loop = loop };
        for (int f = 0; f <= 30; f++)
        {
            float t = f / 30f;
            build.Set(f, 1, new(Quaternion.Identity, body.Rest[1].Position + new Vector3(0, 0, -speed * t)));
            build.Set(f, 4, new(Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.Sin(t * MathF.Tau) * swing), body.Rest[4].Position));
        }
        build.Events.Add(new() { Name = "step", Time = .25f, Value = 1 });
        build.ExtractRoot(body, 1, RootMotionParts.Ground);
        return build.Build();
    }

    public static void Same(Quaternion a, Quaternion b, float tolerance, string what) => Check.Near(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 1, tolerance, what);
    public static void Same(Vector3 a, Vector3 b, float tolerance, string what) => Check.Near(Vector3.Distance(a, b), 0, tolerance, what);
}

static class AnimationClipTests
{
    [Test]
    public static void RotationsPackClosely()
    {
        var random = new Random(5);
        Span<ushort> words = stackalloc ushort[3];
        for (int i = 0; i < 500; i++)
        {
            var q = Quaternion.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
            AnimationClip.Pack(q, words);
            AnimationBody.Same(AnimationClip.Unpack(words), q, 1e-6f, "a packed turn");
        }
        AnimationClip.Pack(Quaternion.Identity, words);
        Check.That(AnimationClip.Unpack(words) == Quaternion.Identity, "no turn stays exactly none");
    }

    [Test]
    public static void SamplesComeBack()
    {
        var body = AnimationBody.Make();
        var clip = AnimationBody.Walk(body, "walk", 1.5f);
        var pose = new Pose(body.Count);
        clip.Sample(.25f, pose, body.Rest);
        AnimationBody.Same(pose.Rotations[4], Quaternion.CreateFromAxisAngle(Vector3.UnitX, .6f), 1e-4f, "the thigh a quarter through");
        // (the root goes back by as much as the hips went, so what hangs under it is left as it was)
        AnimationBody.Same(pose.Positions[0] + pose.Positions[1], body.Rest[1].Position, 1e-4f, "the hips stay: the way went to the root track");
        AnimationBody.Same(pose.Positions[8], body.Rest[8].Position, 0, "a bone the clip does not move is at rest");
        clip.Sample(1.25f, pose, body.Rest);
        AnimationBody.Same(pose.Rotations[4], Quaternion.CreateFromAxisAngle(Vector3.UnitX, .6f), 1e-4f, "a loop goes round");
        Check.That(!clip.Moves(8) && clip.Moves(4), "which bones move");
    }

    [Test]
    public static void RootMotionAddsUpOverLoops()
    {
        var clip = AnimationBody.Walk(AnimationBody.Make(), "walk", 1.5f);
        AnimationBody.Same(clip.RootBetween(0, 1).Move, new(0, 0, -1.5f), 1e-4f, "one round");
        AnimationBody.Same(clip.RootBetween(.5f, 2.75f).Move, new(0, 0, -1.5f * 2.25f), 1e-3f, "over two ends");
        AnimationBody.Same(clip.RootBetween(.75f, .25f).Move, new(0, 0, .75f), 1e-3f, "backwards");
        clip.UseRootMotion = false;
        Check.That(clip.RootBetween(0, 1).Move == Vector3.Zero, "not used: none");
    }

    [Test]
    public static void TurningRootIsTakenOutOfTheBones()
    {
        var body = AnimationBody.Make();
        var build = new AnimationClipBuilder("turn", body.Count, 11, 10);
        for (int f = 0; f <= 10; f++) build.Set(f, 1, new(Quaternion.CreateFromAxisAngle(Vector3.UnitY, f * .1f), body.Rest[1].Position));
        var clip = build.ExtractRoot(body, 1, RootMotionParts.GroundAndTurn).Build();
        var pose = new Pose(body.Count); var model = new Matrix4x4[body.Count];
        clip.Sample(1, pose, body.Rest);
        pose.ToModel(body.Parents, model);
        AnimationBody.Same(BoneTransform.FromMatrix(model[1]).Rotation, Quaternion.Identity, 1e-5f, "the hips look ahead");
        AnimationBody.Same(clip.RootBetween(0, 1).Turn, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1), 1e-5f, "the body turns");
    }

    [Test]
    public static void AdditiveOverItsReferenceGivesTheClip()
    {
        var body = AnimationBody.Make();
        Pose reference = new(body), pose = new(body), difference = new(body.Count), wanted = new(body.Count);
        reference.Rotations[4] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .2f);
        var whole = AnimationBody.Walk(body, "w", 0);
        var clip = new AnimationClipBuilder(whole, body.Rest).MakeAdditive(reference).Build();
        clip.Sample(.4f, difference, body.Rest); whole.Sample(.4f, wanted, body.Rest);
        pose.CopyFrom(reference);
        pose.Add(difference, 1);
        AnimationBody.Same(pose.Rotations[4], wanted.Rotations[4], 1e-4f, "reference and difference");
    }

    [Test]
    public static void FileRoundTrip()
    {
        var body = AnimationBody.Make();
        var set = new AnimationSet(body);
        set.Clips.Add(AnimationBody.Walk(body, "walk", 1.5f));
        var still = AnimationBody.Walk(body, "still", 0, loop: false);
        still.UseRootMotion = false;
        set.Clips.Add(still);
        var stream = new MemoryStream();
        set.Write(stream);
        stream.Position = 0;
        var back = AnimationSet.Read(stream);
        Check.That(back.Skeleton.Matches(body) && back.Clips.Count == 2, "the skeleton and the clips");
        var clip = back.Find("walk");
        Check.That(clip.Loop && clip.UseRootMotion && !back.Clips[1].Loop && !back.Clips[1].UseRootMotion, "the flags");
        Check.That(clip.Events.Length == 1 && clip.Events[0].Name == "step" && clip.Events[0].Time == .25f, "the event");
        Pose a = new(body.Count), b = new(body.Count);
        for (float t = 0; t < 1; t += .13f)
        {
            set.Clips[0].Sample(t, a, body.Rest); clip.Sample(t, b, back.Skeleton.Rest);
            Check.That(a.Rotations.AsSpan().SequenceEqual(b.Rotations) && a.Positions.AsSpan().SequenceEqual(b.Positions), "the same samples, bit for bit");
        }
        Check.That(clip.RootAt(.7f).Move == set.Clips[0].RootAt(.7f).Move, "the root track");
        bool refused = false;
        try { AnimationSet.Read(new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8])); } catch (InvalidDataException) { refused = true; }
        Check.That(refused, "another file is refused");
    }

    [Test]
    public static void ClipNotesSayOnlyWhatDiffers()
    {
        var body = AnimationBody.Make();
        AnimationSet Fresh()
        {
            var set = new AnimationSet(body);
            set.Clips.Add(AnimationBody.Walk(body, "walk", 1.5f));
            set.Clips.Add(AnimationBody.Walk(body, "run", 4));
            set.Clips[1].SetEvents([new AnimationEvent { Name = "step", Time = .1f, Text = "" }]);
            return set;
        }
        var edited = Fresh();
        var own = ClipNotes.Of(Fresh());
        Check.That(ClipNotes.Difference(edited, own).Clips.Count == 0, "nothing said of clips left alone");
        edited.Clips[0].Loop = false;
        edited.Clips[0].SetEvents([new AnimationEvent { Name = "stop", Time = .25f, Value = 2, Text = "heel" }]);
        // (taking every event away is something said, not nothing)
        edited.Clips[1].SetEvents([]);
        var text = ClipNotes.Difference(edited, own).ToText();
        var made = Fresh();
        var notes = ClipNotes.Parse(text);
        notes.Clips.Add(new ClipNote { Name = "gone", Loop = true });
        var unknown = notes.Apply(made);
        Check.That(unknown.Count == 1 && unknown[0] == "gone", "a note for a clip that is not there is named");
        Check.That(!made.Clips[0].Loop && made.Clips[1].Loop, "loop flags");
        Check.That(made.Clips[0].Events.Length == 1 && made.Clips[0].Events[0].Equals(edited.Clips[0].Events[0]), "the event comes back");
        Check.That(made.Clips[1].Events.Length == 0, "the other's events are gone");
        Check.That(ClipNotes.Difference(made, own).ToText() == text, "the same text again");
    }

    [Test]
    public static void AtlasKeysAgreeWithTheirFrames()
    {
        var body = AnimationBody.Make();
        var keyed = KeyedPoses.From(AnimationBody.Walk(body, "walk", 0), body);
        Check.That(keyed.Keys == 30 && keyed.FrameCount == 60 && keyed.Loop, "30 keys a second, two frames each");
        var model = new Matrix4x4[body.Count];
        keyed.Model(20, model);
        AnimationBody.Same(model[5].Translation, keyed.ModelAt(5, 20 / 60f).Translation, 1e-4f, "a frame and the same time");
        var last = keyed.Sample(.999f);
        Check.That(last.First == 59 && last.Next == 0, "the last frame blends into the first");
    }
}

static class AnimationBlendTests
{
    [Test]
    public static void LineAndPlaneWeights()
    {
        Span<float> w = stackalloc float[3];
        BlendWeights.Line([0, 1, 3], 2, w);
        Check.That(w[0] == 0 && w[1] == .5f && w[2] == .5f, "between two");
        BlendWeights.Line([0, 1, 3], 9, w);
        Check.That(w[2] == 1, "past the end");
        Vector2[] at = [new(0, 0), new(0, 1), new(1, 0), new(0, -1), new(-1, 0)];
        Span<float> p = stackalloc float[5];
        foreach (bool directional in new[] { false, true })
        {
            for (int i = 0; i < at.Length; i++)
            {
                BlendWeights.Plane(at, at[i], directional, p);
                Check.Near(p[i], 1, 1e-5f, "a sample alone at its own place");
            }
            BlendWeights.Plane(at, new(.5f, .5f), directional, p);
            float sum = 0; foreach (float x in p) sum += x;
            Check.Near(sum, 1, 1e-5f, "they add up to one");
            Check.Near(p[1], p[2], 1e-5f, "even between two alike");
        }
    }

    [Test]
    public static void MaskedBlendMovesOnlyItsBranch()
    {
        var body = AnimationBody.Make();
        Pose a = new(body), b = new(body);
        for (int i = 0; i < body.Count; i++) b.Rotations[i] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1);
        a.Blend(b, 1, new BoneMask(body.Count).Branch(body, "upperarm", 1).Branch(body, "hand", .5f));
        Check.That(a.Rotations[4] == Quaternion.Identity && a.Rotations[8] == b.Rotations[8], "legs left, the forearm whole");
        AnimationBody.Same(a.Rotations[9], Quaternion.CreateFromAxisAngle(Vector3.UnitX, .5f), 1e-5f, "the hand by half");
    }

    [Test]
    public static void PhaseLockGoesTheShortWay()
    {
        float next = PhaseLock.Follow(.95f, .05f, 1 / 60f, 10);
        Check.That(next > .95f, "forward over the end and not back through the loop");
    }

    [Test]
    public static void LayeredMotionsHoldTheirWeight()
    {
        SparseClip Turned(float angle) => new() { Seconds = 1, Frames = 1, Bones = [0], SampleOf = [0], Rotations = [Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle)], Positions = [Vector3.Zero] };
        var layers = new LayeredPose();
        layers.Begin();
        layers.Motion(1, false); layers.Clip(Turned(.8f), 0, true);
        layers.Bone(0, Quaternion.Identity, Vector3.Zero, out var turn, out _);
        AnimationBody.Same(turn, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .8f), 1e-6f, "one motion alone");
        // One fading out and the next coming in, both the same turn: it never leaves it.
        layers.Begin();
        layers.Motion(.4f, true); layers.Clip(Turned(.8f), 0, true);
        layers.Motion(1, false); layers.Clip(Turned(.8f), 0, true);
        layers.Bone(0, Quaternion.Identity, Vector3.Zero, out turn, out _);
        AnimationBody.Same(turn, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .8f), 1e-6f, "a change between two alike");
    }
}

static class AnimatorTests
{
    const string Machine = """
        {
          "Set": "body",
          "Parameters": [{ "Name": "speed" }, { "Name": "jump", "Kind": "Trigger" }, { "Name": "armed", "Kind": "Bool" }],
          "Masks": [{ "Name": "arm", "Branches": [{ "Bone": "upperarm" }] }],
          "Layers": [
            {
              "Name": "base",
              "States": [
                { "Name": "move", "Motion": { "Kind": "Blend1D", "X": "speed", "Children": [
                  { "At": 0, "Motion": { "Clip": "stand" } }, { "At": 2, "Motion": { "Clip": "walk" } } ] } },
                { "Name": "jump", "Motion": { "Clip": "jump" } }
              ],
              "Transitions": [
                { "From": "move", "To": "jump", "Duration": 0.2, "When": [{ "Parameter": "jump" }], "Interrupt": "Destination" },
                { "From": "jump", "To": "move", "ExitTime": 0.9, "Duration": 0.1 }
              ]
            },
            {
              "Name": "arm", "Mask": "arm",
              "States": [{ "Name": "none" }, { "Name": "aim", "Motion": { "Clip": "aim" } }],
              "Transitions": [
                { "From": "none", "To": "aim", "Duration": 0, "When": [{ "Parameter": "armed" }] },
                { "From": "aim", "To": "none", "Duration": 0, "When": [{ "Parameter": "armed", "Is": "False" }] }
              ]
            }
          ]
        }
        """;

    static AnimationSet Set()
    {
        var body = AnimationBody.Make();
        var set = new AnimationSet(body);
        set.Clips.Add(AnimationBody.Walk(body, "stand", 0, swing: 0));
        set.Clips.Add(AnimationBody.Walk(body, "walk", 2));
        set.Clips.Add(AnimationBody.Walk(body, "jump", 0, loop: false));
        var aim = new AnimationClipBuilder("aim", body.Count, 1, 30);
        for (int b = 0; b < body.Count; b++) aim.Set(0, b, new(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1), body.Rest[b].Position));
        set.Clips.Add(aim.Build());
        return set;
    }

    sealed class Rig
    {
        public readonly AnimatorProgram Program = new("test", AnimatorFile.Parse(Machine), Set());
        public readonly AnimatorRun Run = new();
        public readonly Pose Pose;
        public readonly Pose[] Kept = new Pose[AnimatorProgram.MaxLayers];
        public ParameterValues Parameters; public LayerStates Layers; public FiredEvents Fired; public RigidMotion Root;
        public Rig() { Pose = new(Program.Skeleton.Count); for (int i = 0; i < Kept.Length; i++) Kept[i] = new(Pose.Count); AnimatorRun.Start(Program, ref Parameters, ref Layers); }
        public int Step(float dt) => Run.Advance(Program, ref Parameters, ref Layers, dt, Kept, ref Fired, out Root);
        public Pose Show() { Run.Evaluate(Program, ref Parameters, ref Layers, Kept, Pose); return Pose; }
        public string State(int layer = 0) => Program.StateName(layer, Layers[layer].State);
    }

    [Test]
    public static void FileRoundTrip()
    {
        var file = AnimatorFile.Parse(Machine);
        string text = file.ToText();
        Check.That(AnimatorFile.Parse(text).ToText() == text, "written, read and written again it is the same");
        Check.That(file.Layers[0].States[0].Motion.Children[1].At.X == 2 && file.Layers[0].Transitions[1].ExitTime == .9f, "the values");
        file.Layers[0].States[0].Speed = 0;
        Check.That(AnimatorFile.Parse(file.ToText()).Layers[0].States[0].Speed == 0, "a speed of nought is not taken for the usual one");
        bool refused = false;
        try { AnimatorFile.Parse("{ \"Sett\": \"\" }"); } catch (InvalidDataException) { refused = true; }
        Check.That(refused, "a name it does not know is an error");
    }

    [Test]
    public static void ATriggerIsUsedOnceAndTheEndLeadsBack()
    {
        var rig = new Rig();
        rig.Step(.1f);
        Check.That(rig.State() == "move", "nothing happens by itself");
        rig.Parameters[1] = 1;
        rig.Step(.1f);
        Check.That(rig.State() == "jump" && rig.Layers[0].Changing && rig.Parameters[1] == 0, "the trigger is used up");
        rig.Step(.1f);
        Check.Near(rig.Layers[0].Share, .5f, 1e-4f, "half way after half the time");
        rig.Step(.15f);
        Check.That(!rig.Layers[0].Changing, "the change is over");
        for (int i = 0; i < 6; i++) rig.Step(.1f);
        Check.That(rig.State() == "jump", "not yet at its exit time");
        for (int i = 0; i < 2; i++) rig.Step(.1f);
        Check.That(rig.State() == "move", "past nine tenths it leaves");
    }

    [Test]
    public static void BlendTreeCarriesTheBodyAndSpeaksOnce()
    {
        var rig = new Rig();
        rig.Parameters[0] = 1;
        float gone = 0; int steps = 0;
        for (int i = 0; i < 100; i++) { steps += rig.Step(.01f); gone -= rig.Root.Move.Z; }
        Check.Near(gone, 1, .02f, "half standing, half walking at 2 m/s for a second");
        Check.That(steps == 1, "one step sound of the two clips' two");
        Check.That(rig.Fired[0].Name == "step", "its name");
    }

    [Test]
    public static void MaskedLayerWithNothingInItLetsThrough()
    {
        var rig = new Rig();
        rig.Step(.1f);
        Check.That(rig.Show().Rotations[7] == Quaternion.Identity, "the arm at rest under an empty state");
        rig.Parameters[2] = 1;
        rig.Step(.1f);
        rig.Show();
        AnimationBody.Same(rig.Pose.Rotations[7], Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1), 1e-5f, "the arm aims");
        AnimationBody.Same(rig.Pose.Rotations[2], Quaternion.Identity, 1e-6f, "the spine does not");
    }

    [Test]
    public static void MistakesAreNamed()
    {
        void Refused(Action<AnimatorFile> spoil, string what)
        {
            var file = AnimatorFile.Parse(Machine);
            spoil(file);
            bool refused = false;
            try { _ = new AnimatorProgram("test", file, Set()); } catch (InvalidDataException) { refused = true; }
            Check.That(refused, what);
        }
        Refused(f => f.Layers[0].States[1].Motion.Clip = "fly", "a clip there is not");
        Refused(f => f.Layers[0].Transitions[0].To = "fly", "a state there is not");
        Refused(f => f.Layers[0].Transitions[0].When.Clear(), "a transition that would always go");
        Refused(f => f.Layers[1].Blend = LayerBlend.Additive, "a whole clip on an additive layer");
    }

    [Test]
    public static void SystemMakesPosesAndTakesThemBack()
    {
        var world = new EcsWorld();
        var library = new AnimatorLibrary();
        library.Set("body", Set());
        library.Put("walker", AnimatorFile.Parse(Machine));
        var poses = new AnimatedPoses(); var clock = new AnimationClock { Delta = .1f };
        world.SetService(library); world.SetService(poses); world.SetService(clock);
        var system = new AnimatorSystem(world);
        int id = world.Create();
        var animator = new Animator { Controller = "walker", Speed = 1, Posed = true };
        animator[0] = 2;
        world.Add(id, animator);
        world.Add(id, new RootMotion { Turn = Quaternion.Identity });
        system.Tick(world);
        var pose = poses.Of(world.GetById(id));
        Check.That(pose is { Made: true }, "it has a pose");
        Check.That(pose.Model.AsSpan().SequenceEqual(pose.Previous), "at first it has not moved");
        Check.Near(world.Get<RootMotion>(id).Move.Z, -.2f, 1e-3f, "a tenth of a second of walking");
        system.Tick(world);
        Check.That(!pose.Model.AsSpan().SequenceEqual(pose.Previous), "then it has");
        world.Remove<Animator>(id);
        system.Tick(world);
        Check.That(poses.Of(world.GetById(id)) == null, "without the component it has none");
    }

    [Test]
    public static void ATimelineSetsParametersAndLaysItsClipOver()
    {
        var world = new EcsWorld();
        var library = new AnimatorLibrary();
        library.Set("body", Set());
        library.Put("walker", AnimatorFile.Parse(Machine));
        var poses = new AnimatedPoses();
        world.SetService(library); world.SetService(poses); world.SetService(new AnimationClock());
        var system = new AnimatorSystem(world);
        int id = world.Create();
        world.Add(id, new Animator { Controller = "walker", Speed = 1, Posed = true });
        world.Add(id, new CodexEngine.Timelines.TimelineAnimation { Clip = "aim", Blend = 1, Weight = 1 });
        system.Tick(world);
        var pose = poses.Of(world.GetById(id)).Local;
        var aim = library[library.Find("walker")].Set.Find("aim");
        var wanted = new Pose(pose.Count);
        aim.Sample(0, wanted, AnimationBody.Make().Rest);
        AnimationBody.Same(pose.Rotations[8], wanted.Rotations[8], 1e-5f, "the timeline's clip is what shows");
        world.Remove<CodexEngine.Timelines.TimelineAnimation>(id);
        system.Tick(world);
        AnimationBody.Same(poses.Of(world.GetById(id)).Local.Rotations[2], Quaternion.Identity, 1e-3f, "without it the machine's own pose");
        library.SetParameter(world, id, "speed", 1.5f);
        library.SetParameter(world, id, "nothing", 1);
        Check.Near(world.Get<Animator>(id)[0], 1.5f, 1e-6f, "a parameter by name, and an unknown one left alone");
    }
}

static class AnimationIkTests
{
    static Matrix4x4[] Rest(Skeleton body) => body.RestModel.ToArray();

    [Test]
    public static void ALimbReachesItsGoalAndKeepsItsLength()
    {
        var body = AnimationBody.Make();
        var model = Rest(body);
        var goal = new Vector3(.15f, .35f, -.3f);
        TwoBoneIk.Solve(body, model, 4, 5, 6, goal, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .3f), new(0, 0, -1), 1, 1);
        AnimationBody.Same(model[6].Translation, goal, 1e-4f, "the foot is there");
        AnimationBody.Same(BoneTransform.FromMatrix(model[6]).Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .3f), 1e-5f, "turned as asked");
        Check.Near(Vector3.Distance(model[4].Translation, model[5].Translation), Vector3.Distance(body.RestModel[4].Translation, body.RestModel[5].Translation), 1e-4f, "the thigh's length");
        Check.That(model[5].M43 < (model[4].M43 + goal.Z) * .5f, "the knee goes the pole's way");
        model = Rest(body);
        TwoBoneIk.Solve(body, model, 4, 5, 6, new(5, 1, 0), default, new(0, 0, -1));
        Check.Near(Vector3.Distance(model[4].Translation, model[6].Translation), .95f, .002f, "out of reach: stretched toward it");
    }

    [Test]
    public static void AGroupedLimbAgrees()
    {
        var body = AnimationBody.Make();
        Matrix4x4[] a = Rest(body), b = Rest(body);
        var goal = Matrix4x4.CreateTranslation(.15f, .35f, -.3f);
        TwoBoneIk.Solve(body, a, 4, 5, 6, goal.Translation, Quaternion.Identity, new(0, 0, -1), 1, 1);
        TwoBoneIk.Solve(b, [4], [5], [6], goal, new(0, 0, -1));
        for (int i = 4; i <= 6; i++) AnimationBody.Same(a[i].Translation, b[i].Translation, 1e-4f, "the same places");
    }

    [Test]
    public static void ALookMeetsItsTarget()
    {
        var body = AnimationBody.Make();
        var model = Rest(body);
        var target = new Vector3(3, 2, -2);
        AimIk.Solve(body, model, [new() { Bone = 2, Share = .4f }, new() { Bone = 3, Share = 1 }], -Vector3.UnitZ, target, 1);
        var look = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, model[3]));
        Check.Near(Vector3.Dot(look, Vector3.Normalize(target - model[3].Translation)), 1, .01f, "the head looks there");
    }

    [Test]
    public static void AChainReaches()
    {
        Vector3[] joints = [new(0, 0, 0), new(0, 1, 0), new(0, 2, 0), new(0, 3, 0)];
        float off = ChainIk.Solve(joints, [1, 1, 1], new(0, 1.5f, 0), 40);
        Check.Near(off, 0, .01f, "a straight chain folds to a goal on its own line");
        for (int i = 0; i < 3; i++) Check.Near(Vector3.Distance(joints[i], joints[i + 1]), 1, 1e-4f, "each link's length");
        Check.Near(ChainIk.Solve(joints, [1, 1, 1], new(9, 0, 0)), 6, 1e-3f, "out of reach it lies straight");
    }

    [Test]
    public static void FeetFollowTheGround()
    {
        var body = AnimationBody.Make();
        var model = Rest(body);
        var feet = default(FootPlacement);
        FootGround low = new() { Hit = true, Height = -.1f, Normal = Vector3.UnitY }, flat = new() { Hit = true, Normal = Vector3.UnitY };
        for (int i = 0; i < 200; i++) feet.Update(low, flat, 1 / 60f);
        Check.Near(feet.Hips, -.1f, 1e-3f, "the hips go down with the lower foot");
        feet.Apply(body, model, 1, (4, 5, 6), (4, 5, 6));
        Check.Near(model[1].M42, .9f, 2e-3f, "and the pose's do");
    }

    [Test]
    public static void SwingAndTwistAreHeld()
    {
        var limit = new SwingTwistLimit { Axis = Vector3.UnitY, Swing = .5f, TwistMin = -.2f, TwistMax = .3f };
        var inside = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .3f) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, .1f);
        AnimationBody.Same(limit.Clamp(inside), inside, 1e-6f, "inside it is left");
        AnimationBody.Same(limit.Clamp(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1)), Quaternion.CreateFromAxisAngle(Vector3.UnitX, .5f), 1e-5f, "the swing");
        AnimationBody.Same(limit.Clamp(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1)), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .3f), 1e-5f, "the twist");
    }

    [Test]
    public static void AJointRangeProjectsOntoItself()
    {
        var range = new JointRange { Sphere = true, CentreA = 20, CentreB = 5 };
        for (int k = 0; k < JointRange.Slices; k++) range.Reach[k] = 40 + k;
        var (a, b) = range.Point(100, 30);
        var (azimuth, polar) = range.Locate(a, b);
        Check.Near(azimuth, 100, .05f, "the way round"); Check.Near(polar, 30, .02f, "how far");
        var (_, held) = range.Project(100, 170);
        Check.Near(range.Excess(100, held), 0, 1e-3f, "what is projected is inside");
        Check.That(range.Excess(100, 170) > 0, "what was past was not");
    }
}

static class AnimationRetargetTests
{
    [Test]
    public static void OntoItselfNothingChanges()
    {
        var body = AnimationBody.Make();
        var retarget = new PoseRetarget(body, body, BoneMap.ByName(body, body));
        Pose from = new(body), to = new(body.Count);
        AnimationBody.Walk(body, "walk", 1).Sample(.3f, from, body.Rest);
        from.Positions[1] += new Vector3(0, -.1f, .2f);
        retarget.Apply(from, to);
        for (int i = 0; i < body.Count; i++) AnimationBody.Same(to.Rotations[i], from.Rotations[i], 1e-5f, body.Names[i]);
        // (where they stand: the way the clip's root went back is in the hips now, and the root is at rest)
        for (int i = 1; i < body.Count; i++) AnimationBody.Same(Stands(to, i), Stands(from, i), 1e-4f, body.Names[i]);

        Vector3 Stands(Pose pose, int bone)
        {
            var m = Matrix4x4.Identity;
            for (int i = bone; i >= 0; i = body.Parents[i]) m *= pose[i].ToMatrix();
            return m.Translation;
        }
    }

    [Test]
    public static void ABiggerBodyWithAnotherRestStandsAlike()
    {
        var body = AnimationBody.Make();
        var big = AnimationBody.Make(2, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -.8f));
        var retarget = new PoseRetarget(body, big, BoneMap.ByName(body, big));
        Check.Near(retarget.Scale, 2, 1e-4f, "twice as high");
        Pose from = new(body), to = new(body.Count);
        from.Positions[1] += new Vector3(0, -.1f, 0);
        retarget.Apply(from, to);
        var model = new Matrix4x4[body.Count];
        to.ToModel(big.Parents, model);
        Check.Near(model[1].M42, 1.8f, 1e-3f, "the hips go down twice as far");
        var arm = Vector3.Normalize(model[8].Translation - model[7].Translation);
        var wanted = Vector3.Normalize(body.RestModel[8].Translation - body.RestModel[7].Translation);
        Check.Near(Vector3.Dot(arm, wanted), 1, 1e-4f, "the hanging arm is held out as the source's");
    }

    [Test]
    public static void APoseIsCopiedByPlace()
    {
        var body = AnimationBody.Make();
        var map = BoneMap.ByPlace(body.RestModel, body.RestModel, body.Parents, .08f, out float worst);
        Check.That(worst < 1e-5f && map[0] == -1 && map[6] == 6, "each finds itself, the root none");
        var copy = new PoseCopy(map, body.RestModel, body.Parents);
        var pose = new Pose(body); Matrix4x4[] from = new Matrix4x4[body.Count], to = new Matrix4x4[body.Count];
        pose.Rotations[4] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .7f);
        pose.ToModel(body.Parents, from);
        copy.Apply(from, to);
        for (int i = 1; i < body.Count; i++) Check.That(to[i] == from[i], "bit for bit");
        AnimationBody.Same(to[0].Translation, from[0].Translation, 1e-5f, "the root follows the hips");
    }
}

static class AnimationRagdollTests
{
    [Test]
    public static void AProfileFallsAndIsReadBack()
    {
        var body = AnimationBody.Make();
        var profile = RagdollProfile.Guess(body, ["hips", "spine", "thigh", "shin", "upperarm", "forearm"]);
        Check.That(RagdollProfile.Parse(profile.ToText()).ToText() == profile.ToText(), "its file");
        float mass = 0; foreach (var p in profile.Parts) mass += p.Mass;
        Check.Near(mass, 75, .1f, "its mass");
        using var physics = new Runtime.CollisionWorld(new Runtime.CollisionLayerPair(1, 1));
        using var ragdoll = new Ragdoll(physics, profile, body, 1);
        var model = body.RestModel.ToArray(); var back = new Matrix4x4[body.Count];
        var world = Matrix4x4.CreateTranslation(0, 20, 0);
        ragdoll.Start(model, world, new(1, 0, 0));
        ragdoll.ToModel(world, back);
        for (int i = 0; i < body.Count; i++) AnimationBody.Same(back[i].Translation, model[i].Translation, 1e-3f, "at first it stands as it stood");
        for (int i = 0; i < 30; i++) { physics.Step(1 / 60f); ragdoll.Update(1 / 60f); }
        ragdoll.ToModel(world, back);
        Check.Near(back[1].M41, .5f, .15f, "it goes on as it was moving");
        Check.That(back[1].M42 < .2f, "and falls");
        ragdoll.Drive(model, .5f);
        ragdoll.Stop();
        Check.That(!ragdoll.Active && ragdoll.Built, "stopped it keeps its pose");
    }
}
