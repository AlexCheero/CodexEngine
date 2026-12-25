using System.Numerics;
using CodexEngine.Runtime.Animation;
using CodexEngine.Timelines;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Tests;

/// <summary>State machines of animation: blends by weights of their own, changes cut short, and long runs.</summary>
static class RuntimeStateTests
{
    const string Machine = """
        {
          "Set": "body",
          "Parameters": [{ "Name": "a" }, { "Name": "b" }, { "Name": "go", "Kind": "Trigger" }, { "Name": "on", "Kind": "Trigger" }],
          "Layers": [{
            "Name": "base",
            "States": [
              { "Name": "mix", "Motion": { "Kind": "Direct", "Children": [
                { "Parameter": "a", "Motion": { "Clip": "none" } }, { "Parameter": "b", "Motion": { "Clip": "turned" } } ] } },
              { "Name": "turned", "Motion": { "Clip": "turned" } },
              { "Name": "back", "Motion": { "Clip": "back" } }
            ],
            "Transitions": [
              { "From": "mix", "To": "turned", "Duration": 1, "When": [{ "Parameter": "go" }], "Interrupt": "INTERRUPT" },
              { "From": "turned", "To": "back", "Duration": 1, "When": [{ "Parameter": "on" }] },
              { "From": "mix", "To": "back", "Duration": 1, "When": [{ "Parameter": "on" }] }
            ]
          }]
        }
        """;

    sealed class Rig
    {
        public readonly AnimatorProgram Program; public readonly AnimatorRun Run = new(); public readonly Pose Pose; public readonly Pose[] Kept;
        public ParameterValues Parameters; public LayerStates Layers; FiredEvents fired;
        public Rig(string interrupt, bool keeps = true)
        {
            var body = AnimationBody.Make(); var set = new AnimationSet(body);
            foreach (var (name, turn) in new[] { ("none", 0f), ("turned", .8f), ("back", -.8f) })
            {
                var clip = new AnimationClipBuilder(name, body.Count, 1, 30);
                for (int b = 0; b < body.Count; b++) clip.Set(0, b, new(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, turn), body.Rest[b].Position));
                set.Clips.Add(clip.Build());
            }
            Program = new("test", AnimatorFile.Parse(Machine.Replace("INTERRUPT", interrupt)), set);
            Pose = new(body.Count); if (keeps) { Kept = new Pose[AnimatorProgram.MaxLayers]; for (int i = 0; i < Kept.Length; i++) Kept[i] = new(body.Count); }
            AnimatorRun.Start(Program, ref Parameters, ref Layers);
        }
        public void Step(float dt) => Run.Advance(Program, ref Parameters, ref Layers, dt, Kept, ref fired, out _);
        /// <summary>How far the first bone is turned about Z.</summary>
        public float Turn() { Run.Evaluate(Program, ref Parameters, ref Layers, Kept, Pose); var q = Pose.Rotations[0]; return 2 * MathF.Atan2(q.Z, q.W); }
        public string State => Program.StateName(0, Layers[0].State);
    }

    [Test]
    public static void WeightsOfTheirOwnAreShares()
    {
        var rig = new Rig("None");
        foreach (var (a, b, share) in new[] { (0f, 0f, 0f), (1, 0, 0), (0, 3, 1), (2, 2, .5f), (3, 1, .25f), (-5, 1, 1) })
        {
            rig.Parameters[0] = a; rig.Parameters[1] = b; rig.Step(.01f);
            Check.Near(rig.Turn(), .8f * share, .01f, $"{a} to {b}");
            var playing = AnimatorRun.Playing(rig.Program, ref rig.Parameters, rig.Layers[0], 0);
            Check.Near(playing.Sum(p => p.Weight), 1, 1e-5f, "all of it is shown by some clip");
        }
    }

    /// <summary>However a change is cut short, what shows goes on from where it was: by no more than its pace.</summary>
    [Test]
    public static void AChangeCutShortDoesNotJump()
    {
        foreach (var interrupt in new[] { "Source", "Destination", "Either" })
        {
            var rig = new Rig(interrupt); rig.Parameters[0] = 1; rig.Step(.01f); rig.Parameters[2] = 1;
            float before = rig.Turn(); bool cut = false;
            for (int i = 0; i < 220; i++)
            {
                if (i == 40) rig.Parameters[3] = 1;
                rig.Step(.01f); float now = rig.Turn();
                Check.That(MathF.Abs(now - before) < .03f, $"{interrupt}, step {i}: from {before} to {now}"); before = now;
                if (i == 41) cut = rig.State == "back" && rig.Layers[0].From == LayerState.Kept;
            }
            Check.That(cut && rig.State == "back" && !rig.Layers[0].Changing, $"{interrupt}: it was cut short and came to an end"); Check.Near(rig.Turn(), -.8f, .001f, "what it ended in");
            Check.That(rig.Parameters[3] == 0, "its trigger is used up");
        }
        var whole = new Rig("None"); whole.Parameters[0] = 1; whole.Step(.01f); whole.Parameters[2] = 1; whole.Step(.01f); whole.Parameters[3] = 1;
        for (int i = 0; i < 90; i++) { whole.Step(.01f); Check.That(whole.State == "turned" && whole.Parameters[3] == 1, "one that may not be cut short is not, and the trigger waits"); }
        for (int i = 0; i < 20; i++) whole.Step(.01f);
        Check.That(whole.State == "back" && whole.Parameters[3] == 0, "until it is over");
    }

    [Test]
    public static void WithoutAKeptPoseItGoesOnFromTheNextState()
    {
        var rig = new Rig("Either", keeps: false); rig.Parameters[0] = 1; rig.Step(.01f); rig.Parameters[2] = 1; for (int i = 0; i < 40; i++) rig.Step(.01f);
        rig.Parameters[3] = 1; rig.Step(.01f);
        Check.That(rig.State == "back" && rig.Program.StateName(0, rig.Layers[0].From) == "turned", "from the one it was going to"); Check.That(float.IsFinite(rig.Turn()), "and shows something");
    }

    [Test]
    public static void ATimelineLaysItsClipOver()
    {
        var rig = new Rig("None"); rig.Parameters[0] = 1; rig.Step(.01f);
        float Laid(string clip, float weight, string from = "", float blend = 1) { rig.Turn(); rig.Run.Overlay(rig.Program.Set, new TimelineAnimation { Clip = clip, Weight = weight, From = from, Blend = blend, Time = 7, Loop = true, FromTime = -3 }, rig.Pose); var q = rig.Pose.Rotations[0]; return 2 * MathF.Atan2(q.Z, q.W); }
        Check.Near(Laid("turned", 1), .8f, .001f, "all of it"); Check.Near(Laid("turned", .5f), .4f, .01f, "half of it"); Check.Near(Laid("turned", 0), 0, .001f, "none");
        Check.Near(Laid("fly", 1), 0, .001f, "a clip there is not"); Check.Near(Laid("turned", 1, "back", .5f), 0, .01f, "half way between two"); Check.Near(Laid("turned", 1, "back", .75f), .4f, .02f, "three quarters");
    }
}
