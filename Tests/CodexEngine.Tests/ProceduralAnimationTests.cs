using CodexEngine.Rendering;
using CodexEngine.Rendering.Procedural;
using CodexEngine.Runtime.Animation;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>A whole person's skeleton in the ways of naming, facing and measuring that tools have.</summary>
static class PersonBody
{
    static readonly string[] Plain =
        ["Root", "Hips", "Spine", "Chest", "Neck", "Head", "LeftClavicle", "LeftUpperArm", "LeftLowerArm", "LeftHand", "LeftHandMiddle1", "RightClavicle", "RightUpperArm", "RightLowerArm", "RightHand", "RightHandMiddle1",
         "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "LeftToes", "RightUpperLeg", "RightLowerLeg", "RightFoot", "RightToes", "Prop"];
    public static readonly int[] Parents = [-1, 0, 1, 2, 3, 4, 3, 6, 7, 8, 9, 3, 11, 12, 13, 14, 1, 16, 17, 18, 1, 20, 21, 22, 0];
    static readonly Vector3[] Places =
        [new(0, 0, 0), new(0, .98f, 0), new(0, 1.08f, 0), new(0, 1.28f, .01f), new(0, 1.52f, .01f), new(0, 1.6f, -.01f), new(-.05f, 1.46f, 0), new(-.18f, 1.45f, .01f), new(-.45f, 1.45f, .02f), new(-.7f, 1.45f, .01f), new(-.79f, 1.45f, .01f),
         new(.05f, 1.46f, 0), new(.18f, 1.45f, .01f), new(.45f, 1.45f, .02f), new(.7f, 1.45f, .01f), new(.79f, 1.45f, .01f),
         new(-.09f, .94f, 0), new(-.1f, .52f, -.01f), new(-.1f, .09f, .02f), new(-.11f, .02f, -.11f), new(.09f, .94f, 0), new(.1f, .52f, -.01f), new(.1f, .09f, .02f), new(.11f, .02f, -.11f), new(.5f, 0, 0)];

    /// <param name="name">Makes the tool's name of a plain one.</param>
    /// <param name="to">From metres facing -Z to the space it is in; its bones' own axes are turned at random.</param>
    public static Skeleton Make(Func<string, string> name = null, Matrix? to = null)
    {
        var random = new Random(3);
        var model = new N.Matrix4x4[Plain.Length];
        for (int b = 0; b < model.Length; b++)
        {
            // (row vectors: the bone's own turn first; a scale in the space stays out of the bones)
            model[b] = N.Matrix4x4.CreateFromYawPitchRoll(random.NextSingle() * 6, random.NextSingle() * 3, random.NextSingle() * 6);
            model[b].Translation = Vector3.Transform(Places[b], to ?? Matrix.Identity).ToNumerics();
        }
        return Skeleton.FromModel(Plain.Select(name ?? (n => n)).ToArray(), Parents, model);
    }

    public static int Index(string plain) => Array.IndexOf(Plain, plain);

    static (string Side, string Part) Split(string n) => n.StartsWith("Left") ? ("Left", n[4..]) : n.StartsWith("Right") ? ("Right", n[5..]) : ("", n);
    public static string Mixamo(string n)
    {
        var (side, part) = Split(n);
        return "mixamorig:" + side + part switch { "Clavicle" => "Shoulder", "UpperArm" => "Arm", "LowerArm" => "ForeArm", "UpperLeg" => "UpLeg", "LowerLeg" => "Leg", "Toes" => "ToeBase", "Chest" => "Spine1", _ => part };
    }
    public static string Unreal(string n)
    {
        var (side, part) = Split(n);
        return part switch { "UpperLeg" => "thigh", "LowerLeg" => "calf", "Toes" => "ball", "Hips" => "pelvis", "Spine" => "spine_01", "Chest" => "spine_02", "Neck" => "neck_01", "HandMiddle1" => "middle_01", _ => part.ToLowerInvariant() } + (side == "" ? "" : side == "Left" ? "_l" : "_r");
    }
    public static string Blender(string n)
    {
        var (side, part) = Split(n);
        return part switch { "Clavicle" => "shoulder", "UpperArm" => "upper_arm", "LowerArm" => "forearm", "UpperLeg" => "thigh", "LowerLeg" => "shin", "Toes" => "toe", "Hips" => "spine", "Spine" => "spine.001", "Chest" => "spine.003", "Neck" => "spine.004", "Head" => "spine.006", _ => part.ToLowerInvariant() } + (side == "" ? "" : side == "Left" ? ".L" : ".R");
    }
    public static string Biped(string n)
    {
        var (side, part) = Split(n);
        return "Bip01 " + (side == "" ? "" : side[..1] + " ") + part switch { "LowerArm" => "Forearm", "UpperLeg" => "Thigh", "LowerLeg" => "Calf", "Hips" => "Pelvis", "HandMiddle1" => "Finger2", "Toes" => "Toe0", _ => part };
    }
    public static string Joints(string n)
    {
        var (side, part) = Split(n);
        return (side == "" ? "" : side[..1].ToLowerInvariant()) + part switch { "Clavicle" => "Collar", "UpperArm" => "Shoulder", "LowerArm" => "Elbow", "Hand" => "Wrist", "UpperLeg" => "Hip", "LowerLeg" => "Knee", "Foot" => "Ankle", _ => part };
    }
}

static class ProceduralAnimationTests
{
    [Test]
    public static void BonesAreToldByTheirNames()
    {
        string[] roles = ["LeftUpperArm", "LeftLowerArm", "LeftHand", "RightUpperArm", "RightLowerArm", "RightHand", "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "RightUpperLeg", "RightLowerLeg", "RightFoot", "Hips", "Spine", "Chest", "Neck"];
        foreach (var naming in new Func<string, string>[] { n => n, PersonBody.Mixamo, PersonBody.Unreal, PersonBody.Blender, PersonBody.Biped, PersonBody.Joints, n => "Hero_" + PersonBody.Mixamo(n)[10..] })
        {
            var body = PersonBody.Make(naming);
            var found = FigureRig.Find(body);
            for (int i = 0; i < roles.Length; i++)
                Check.That(found[i] == PersonBody.Index(roles[i]), $"{(FigureBone)i} is {naming(roles[i])}, not {body.Names[found[i]]}");
        }
    }

    [Test]
    public static void BonesThatDoNotSayAreAskedFor()
    {
        var body = PersonBody.Make(n => n == "LeftHand" ? "grabber" : n);
        string said = "";
        try { _ = new FigureRig(body); } catch (InvalidDataException e) { said = e.Message; }
        Check.That(said.Contains("LeftHand") && said.Contains("grabber") && !said.Contains("which are RightHand"), "it says which is missing and what there is: " + said);
        var rig = new FigureRig(body, new Dictionary<FigureBone, string> { [FigureBone.LeftHand] = "grabber" });
        Check.That(rig[FigureBone.LeftHand] == PersonBody.Index("LeftHand"), "a bone named by hand");
        bool refused = false;
        try { _ = new FigureRig(AnimationBody.Make()); } catch (InvalidDataException) { refused = true; }
        Check.That(refused, "a body of one leg is refused");
    }

    /// <summary>The bones' places through a clip, in metres facing -Z, with the clip's own way added.</summary>
    static Vector3[][] Places(FigureRig rig, AnimationClip clip, bool goes = false)
    {
        var pose = new Pose(rig.Skeleton); var model = new N.Matrix4x4[rig.Skeleton.Count];
        var frames = new Vector3[clip.Frames][];
        for (int f = 0; f < frames.Length; f++)
        {
            pose.Set(rig.Skeleton.Rest);
            clip.SampleFrame(f, pose, rig.Skeleton.Rest);
            pose.ToModel(rig.Skeleton.Parents, model);
            var way = goes && clip.HasRootMotion ? clip.RootAt(f / clip.Rate).Move : default;
            frames[f] = model.Select(m => Vector3.Transform((m.Translation + way).ToFramework(), rig.ToFigure)).ToArray();
        }
        return frames;
    }

    [Test]
    public static void AnyFacingAndUnitGivesTheSameWalk()
    {
        var plain = new FigureRig(PersonBody.Make());
        var clip = PlaceholderClips.Find("walk");
        var want = Places(plain, PlaceholderClips.Make(plain, clip), true);
        var turned = Matrix.CreateRotationY(MathF.PI);
        foreach (var (to, scale, what) in new[]
        {
            (Matrix.CreateScale(100), .01f, "centimetres"),
            (turned, 1f, "facing +Z"),
            (Matrix.CreateRotationY(MathF.PI / 2) * Matrix.CreateScale(100) * Matrix.CreateTranslation(300, 0, 500), .01f, "facing along x, off its origin"),
            (Matrix.CreateRotationX(MathF.PI / 2), 1f, "z up"),
        })
        {
            var rig = new FigureRig(PersonBody.Make(null, to));
            Check.Near(rig.Scale / scale, 1, .02f, $"{what}: the unit");
            var got = Places(rig, PlaceholderClips.Make(rig, clip), true);
            Check.That(got.Length == want.Length, $"{what}: as many frames");
            float worst = 0;
            // (the legs give the unit, so the size may be a hundredth off; the last bone hangs beside the hips and stays)
            for (int f = 0; f < want.Length; f++) for (int b = 1; b < want[f].Length - 1; b++) worst = Math.Max(worst, Vector3.Distance(got[f][b], want[f][b]));
            Check.That(worst < .03f, $"{what}: the walk is the same to {worst} m");
        }
        // Left and right named from in front of it: the toes say which way it faces.
        var mirrored = new FigureRig(PersonBody.Make(n => n.StartsWith("Left") ? "Right" + n[4..] : n.StartsWith("Right") ? "Left" + n[5..] : n));
        Check.That(mirrored[FigureBone.LeftFoot] == PersonBody.Index("LeftFoot"), "sides named the wrong way round are set right");
        // A child is posed as a grown body its own size over.
        var child = new FigureRig(PersonBody.Make(null, Matrix.CreateScale(.5f)));
        Check.That(child.Scale is > 1.8f and < 2.2f, $"half the size: {child.Scale}");
        Check.Near(PlaceholderClips.Make(child, clip).RootAt(10).Move.Length() * child.Scale, PlaceholderClips.Make(plain, clip).RootAt(10).Move.Length(), .08f, "its stride is as much shorter");
    }

    [Test]
    public static void AStandingFootStaysWhereItIs()
    {
        var rig = new FigureRig(PersonBody.Make());
        foreach (string name in new[] { "walk", "walk_back", "walk_left", "crouch_walk", "run" })
        {
            var clip = PlaceholderClips.Make(rig, PlaceholderClips.Find(name));
            var at = Places(rig, clip, true);
            int steps = 0;
            foreach (var e in clip.Events)
            {
                if (e.Name != "step") continue;
                steps++;
                int foot = rig[e.Text == "left" ? FigureBone.LeftFoot : FigureBone.RightFoot];
                // The middle of the stance is a quarter of the stride after the foot came down (its phase 0).
                int middle = (int)MathF.Round((e.Text == "left" ? 0 : .5f) * (clip.Frames - 1));
                var a = at[middle][foot]; var b = at[middle + 1][foot];
                float went = Vector3.Distance(at[middle][1], at[middle + 1][1]), slid = new Vector2(b.X - a.X, b.Z - a.Z).Length();
                // (squatting, the ankle rolls over a flat foot sooner)
                Check.That(slid < went * (name == "crouch_walk" ? .25f : .12f), $"{name}: the {e.Text} foot slides {slid * 1000:0.0} mm while the body goes {went * 1000:0.0}");
            }
            Check.That(steps == 2, $"{name}: two steps a stride, not {steps}");
            float least = at.Min(f => Math.Min(f[rig[FigureBone.LeftFoot]].Y, f[rig[FigureBone.RightFoot]].Y));
            Check.That(least > .05f, $"{name}: an ankle is never in the ground ({least})");
        }
    }

    [Test]
    public static void EveryClipHoldsTogether()
    {
        var skeleton = PersonBody.Make(PersonBody.Mixamo, Matrix.CreateScale(100));
        var rig = new FigureRig(skeleton);
        var set = PlaceholderClips.Make(rig, PlaceholderClips.All);
        Check.That(set.Clips.Count == PlaceholderClips.All.Count && set.Clips.Select(c => c.Name).Distinct().Count() == set.Clips.Count, "one clip each");
        (int, int)[] limbs = [(7, 8), (8, 9), (12, 13), (13, 14), (16, 17), (17, 18), (20, 21), (21, 22)];
        var rest = skeleton.RestModel.ToArray().Select(m => Vector3.Transform(m.Translation.ToFramework(), rig.ToFigure)).ToArray();
        foreach (var clip in set.Clips)
        {
            var at = Places(rig, clip);
            foreach (var frame in at)
            {
                Check.That(frame.All(p => float.IsFinite(p.X + p.Y + p.Z) && p.Length() < 4), $"{clip.Name}: every bone is somewhere near");
                foreach (var (a, b) in limbs) Check.Near(Vector3.Distance(frame[a], frame[b]), Vector3.Distance(rest[a], rest[b]), .01f, $"{clip.Name}: {skeleton.Names[b]} keeps its length");
                Check.That(Vector3.Distance(frame[24], rest[24]) < 1e-3f && Vector3.Distance(frame[0], rest[0]) < 1e-3f, $"{clip.Name}: bones that are not the body's stay");
            }
            // No jerk anywhere, the turn of a loop among it: a step between frames is not far over the ones beside it.
            float fastest = 0;
            for (int f = 1; f < at.Length; f++) for (int b = 1; b < 24; b++) fastest = Math.Max(fastest, Vector3.Distance(at[f][b], at[f - 1][b]) * clip.Rate);
            Check.That(fastest < 14, $"{clip.Name}: nothing goes faster than {fastest} m/s");
            if (!clip.Loop) continue;
            float open = at[0].Zip(at[^1], Vector3.Distance).Max();
            Check.That(open < 1e-3f, $"{clip.Name}: the last frame is the first ({open})");
            // What a bone's speed changes by from frame to frame, over the turn and at most elsewhere.
            float turn = 0, most = 0;
            for (int f = 1; f < at.Length; f++)
                for (int b = 1; b < 24; b++)
                {
                    var next = f + 1 < at.Length ? at[f + 1][b] : at[1][b];
                    float change = Vector3.Distance(at[f][b] - at[f - 1][b], next - at[f][b]) * clip.Rate;
                    if (f + 1 < at.Length) most = Math.Max(most, change); else turn = Math.Max(turn, change);
                }
            Check.That(turn < most * 1.1f + .1f, $"{clip.Name}: it goes on over its turn (a change of {turn} m/s, {most} at most elsewhere)");
        }
        Check.That(set.Find("idle").Duration > 1 && !set.Find("idle").HasRootMotion && set.Find("walk") is { HasRootMotion: true, UseRootMotion: false, Loop: true }, "what a clip says of itself");
        Check.That(PlaceholderClips.Make(rig, PlaceholderClips.Find("walk"), new() { RootMotion = true }).UseRootMotion, "root motion when it is asked for");
        Check.Near(set.Find("walk") is var walk ? walk.RootAt(walk.Duration).Move.Length() / walk.Duration : 0, 135, 3, "its speed in the skeleton's unit");
    }

    [Test]
    public static void ASetComesBackAndItsMachineRuns()
    {
        var folder = Directory.CreateTempSubdirectory("codex-placeholders-").FullName;
        try
        {
            var rig = new FigureRig(PersonBody.Make());
            var set = PlaceholderClips.Make(rig, PlaceholderClips.All);
            // (a pose held still has no samples at all)
            Check.That(set.Clips.Exists(c => c.Stride == 0), "one of them does not move");
            set.Save(Path.Combine(folder, "person.cxanim"));
            var back = AnimationSet.Load(Path.Combine(folder, "person.cxanim"));
            Check.That(back.Clips.Count == set.Clips.Count && back.Skeleton.Matches(set.Skeleton), "the file has them all");
            PlaceholderClips.Machine(set, "person", rig.Scale).Save(Path.Combine(folder, "person.animator.json"));
            var program = new AnimatorProgram("person", AnimatorFile.Load(Path.Combine(folder, "person.animator.json")), back);
            var run = new AnimatorRun(); var parameters = new ParameterValues(); var layers = new LayerStates(); var events = new FiredEvents();
            var kept = new Pose[AnimatorProgram.MaxLayers]; for (int i = 0; i < kept.Length; i++) kept[i] = new Pose(back.Skeleton);
            AnimatorRun.Start(program, ref parameters, ref layers);
            string Now(float seconds)
            {
                for (int i = 0; i < seconds * 60; i++) run.Advance(program, ref parameters, ref layers, 1 / 60f, kept, ref events, out _);
                ReadOnlySpan<LayerState> shown = layers;
                return program.StateName(0, shown[0].State);
            }
            int P(string name) => program.FindParameter(name);
            Check.That(Now(.5f) == "Move", "it stands");
            parameters[P("Crouched")] = 1; Check.That(Now(.5f) == "Crouch", "it crouches");
            parameters[P("Crouched")] = 0; Check.That(Now(.5f) == "Move", "and rises");
            parameters[P("Jump")] = 1; parameters[P("Airborne")] = 1; Check.That(Now(.1f) == "Jump", "it jumps");
            Check.That(Now(1) == "Fall", "and falls");
            parameters[P("Airborne")] = 0; Check.That(Now(.1f) == "Land", "and lands");
            Check.That(Now(1) == "Move", "and stands again");
            // Clips nobody has, and a machine over what there is.
            var few = new AnimationSet(rig.Skeleton); few.Clips.Add(set.Find("swim"));
            _ = new AnimatorProgram("few", PlaceholderClips.Machine(few, "few"), few);
            bool refused = false;
            try { PlaceholderClips.Find("moonwalk"); } catch (KeyNotFoundException) { refused = true; }
            Check.That(refused, "a clip there is not");
        }
        finally { Directory.Delete(folder, true); }
    }

    [Test]
    public static void AFigureAllocatesNothingOnceWarm()
    {
        var rig = new FigureRig(PersonBody.Make());
        var figure = new ProceduralFigure { Probe = (Vector3 p, float above, float below, out Vector3 hit, out Vector3 normal) => { hit = new(p.X, 0, p.Z); normal = Vector3.Up; return true; } };
        var pose = new Pose(rig.Skeleton);
        var gait = new BodyGait();
        double time = 0; float z = 0;
        void Go(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                time += 1 / 60.0; z -= i / 40 % 4 * .03f;
                var input = new FigureInput { Feet = new(0, 0, z), Grounded = true, Life = 1, Punch = i % 90 / 60f, Crouched = i / 120 % 2 == 1, HandsUp = i / 200 % 2, Guard = 1 };
                figure.Observe(ref gait, input, time);
                figure.Pose(rig.Rig, ref gait, input, (float)time);
                rig.Apply(figure.Bones.AsSpan(0, rig.Skeleton.Count), pose);
            }
        }
        Go(600);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Go(600);
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, $"{GC.GetAllocatedBytesForCurrentThread() - before} bytes over 600 ticks");
    }

    sealed class Bowing : ProceduralFigure
    {
        public int Arms, Last;
        protected override void OnArms(BodyRig rig, in BodyGait gait, in FigureInput pose) => Arms++;
        protected override void OnPose(BodyRig rig, in BodyGait gait, in FigureInput pose)
        {
            Last++;
            var bow = Around(final[rig.Spine].Translation, Matrix.CreateRotationX(-1));
            for (int b = 0; b < rig.Bones; b++) if (rig.Upper[b]) final[b] *= bow;
        }
    }

    [Test]
    public static void ADerivedFigureAddsItsPoses()
    {
        var rig = new FigureRig(PersonBody.Make());
        Vector3 Head(ProceduralFigure figure)
        {
            var gait = new BodyGait(); var input = new FigureInput { Grounded = true, Life = 1, Punch = -1 };
            figure.Observe(ref gait, input, 0);
            figure.Pose(rig.Rig, ref gait, input, 0);
            return figure.Bones[PersonBody.Index("Head")].Translation;
        }
        var bows = new Bowing();
        Vector3 up = Head(new ProceduralFigure()), down = Head(bows);
        Check.That(bows is { Arms: 1, Last: 1 } && down.Y < up.Y - .15f && down.Z < up.Z - .25f, $"it bows forward: {up} to {down}");
    }

    sealed class Louder : GaitTuning
    {
        public float Shout = 1;
        public Dictionary<string, Dictionary<string, float>> Songs = new();
        protected override bool Whole(string key) => key == nameof(Songs);
    }

    [Test]
    public static void TuningsReadWriteAndFollowTheirFile()
    {
        var folder = Directory.CreateTempSubdirectory("codex-tuning-").FullName;
        try
        {
            string path = Path.Combine(folder, "tuning.json");
            var tuning = new Louder { WalkStride = .7f, Shout = 3 };
            tuning.Write(path);
            tuning.WalkStride = .9f; tuning.WalkContact.Lean = .4f; tuning.Songs["a"] = new() { ["high"] = 2 };
            tuning.Write(path, "heavy");
            var own = GaitTuning.Read<Louder>(path); var heavy = GaitTuning.Read<Louder>(path + ":heavy");
            Check.That(own.WalkStride == .7f && own.Shout == 3 && own.Songs.Count == 0 && own.WalkContact.Lean == new GaitTuning().WalkContact.Lean, "the file's own numbers");
            Check.That(heavy.WalkStride == .9f && heavy.Shout == 3 && heavy.WalkContact.Lean == .4f && heavy.Songs["a"]["high"] == 2, "a preset over them");
            Check.That(GaitTuning.PresetsIn(path) is ["heavy"], "the presets' names");
            // Longer strides are what a clip is made with.
            var rig = new FigureRig(PersonBody.Make()); var walk = PlaceholderClips.Find("walk");
            Check.That(PlaceholderClips.Make(rig, walk, new() { Tuning = heavy }).Duration > PlaceholderClips.Make(rig, walk).Duration * 1.1f, "a clip by another tuning");

            var current = new GaitTuning(); var said = new List<string>();
            var live = new LiveFile<GaitTuning>("gait", p => GaitTuning.Read(p), t => current.CopyFrom(t)) { Say = said.Add };
            live.Load(Path.Combine(folder, "none.json"));
            Check.That(current.WalkStride == GaitTuning.Default.WalkStride && said.Count == 0, "no file, no change");
            int version = current.Version;
            live.Load(path);
            Check.That(current.WalkStride == .7f && current.Version != version, "the file is taken, and says it changed");
            File.WriteAllText(path, "{ not json");
            live.Load(path);
            Check.That(current.WalkStride == .7f && said.Count == 1 && said[0].StartsWith("gait:"), "one that cannot be read leaves what was there");
            Check.That(!live.Poll(), "nothing is read again unwatched");
        }
        finally { Directory.Delete(folder, true); }
    }

    [Test]
    public static void JointsAndLimitsComeBackFromTheirFiles()
    {
        var folder = Directory.CreateTempSubdirectory("codex-joints-").FullName;
        try
        {
            string joints = Path.Combine(folder, "joints.json"), limits = Path.Combine(folder, "limits.json");
            // (rounded as it is written, so what is written is what was)
            var table = JointTable.Defaults();
            table.Write(joints);
            Check.That(System.Text.Json.JsonSerializer.Serialize(JointTable.Read(joints)) == System.Text.Json.JsonSerializer.Serialize(table), "the ranges as they were");
            var rig = new FigureRig(PersonBody.Make());
            Check.That(rig.Rig.Limits.Outline.Length > 4 && rig.Rig.Limits.Sitting is > .6f and < 1.1f, "a body without skin has an outline");
            BodyLimits.Save(limits, new() { ["person"] = [rig.Rig.Limits] });
            Check.That(BodyLimits.Of(BodyLimits.Load(limits), "person", 3).ToString() == rig.Rig.Limits.ToString() && BodyLimits.Of(BodyLimits.Load(limits), "dog") == BodyLimits.Default, "the limits as they were");
        }
        finally { Directory.Delete(folder, true); }
    }
}
