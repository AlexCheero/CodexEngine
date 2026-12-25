using System.Numerics;
using CodexEngine.Runtime.Animation;
using R = CodexEngine.Runtime;

namespace CodexEngine.Tests;

/// <summary>Joint ranges against the sphere they are on, limbs that share a hold, bodies gone limp: thrown, struck, driven, come to rest.</summary>
static class RuntimeAnimationTests
{
    static float Between(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) * 180 / MathF.PI;

    static JointRange Range(Random random, bool sphere)
    {
        var r = new JointRange { Sphere = sphere, CentreA = random.Next(-80, 80), CentreB = random.Next(-60, 60), CentreTwistLo = -random.Next(10, 60), CentreTwistHi = random.Next(10, 60) };
        for (int k = 0; k < JointRange.Slices; k++) { r.Reach[k] = 20 + random.NextSingle() * 60; r.TwistLo[k] = -random.Next(5, 40); r.TwistHi[k] = random.Next(5, 40); }
        return r;
    }

    [Test]
    public static void ASwingIsFoundWhereItWasPut()
    {
        var random = new Random(1);
        for (int i = 0; i < 4000; i++)
        {
            var r = Range(random, i % 2 == 0);
            float azimuth = random.NextSingle() * 360, polar = 1 + random.NextSingle() * 88;
            var (a, b) = r.Point(azimuth, polar);
            var (az, p) = r.Locate(a, b);
            Check.Near(p, polar, .05f, "how far"); Check.Near(MathF.Sin((az - azimuth) * MathF.PI / 360) * p, 0, .1f, $"which way ({az}, {azimuth})");
            if (!r.Sphere) continue;
            Check.Near(Between(JointRange.SphereDir(a, b), JointRange.SphereDir(r.CentreA, r.CentreB)), polar, .05f, "the angle between two directions");
            var dir = JointRange.SphereDir(a, b); var (a2, b2) = JointRange.SphereAngles(dir);
            Check.That((JointRange.SphereDir(a2, b2) - dir).Length() < 1e-4f && (r.PointDir(azimuth, polar) - dir).Length() < 1e-4f, "its direction");
        }
        Check.That(JointRange.Wrap(-10) == 350 && JointRange.Wrap(370) == 10 && JointRange.Wrap(720) == 0, "round the circle");
    }

    [Test]
    public static void ARangeHoldsWhatItGrewFrom()
    {
        var random = new Random(2);
        for (int round = 0; round < 300; round++)
        {
            var r = Range(random, true);
            // Each slice's own way: exactly held after.
            var reached = new bool[JointRange.Slices]; var twisted = new bool[JointRange.Slices];
            int k = random.Next(JointRange.Slices);
            float way = k * 360f / JointRange.Slices, polar = 5 + random.NextSingle() * 100, twist = random.NextSingle() * 160 - 80;
            r.Grow(way, polar, twist, reached, twisted);
            Check.That(reached[k] && r.Excess(way, polar) < 1e-3f, $"it holds {polar} degrees");
            // (a twist nearer the centre than half way widens the centre's range alone: it is held there, and further out in proportion)
            float held = polar / Math.Max(1, r.Reach[k]) < .5f ? 0 : polar;
            Check.That(r.TwistExcess(way, held, twist) < .01f, $"and at {held} a twist of {twist} (over by {r.TwistExcess(way, held, twist)})");
            r.Grow(way, float.NaN, 0, reached, twisted);
            var hinge = new JointRange { Kind = JointKind.Hinge, Axis = 30, Min = 5, Max = 20 };
            hinge.Grow(30, 50, 0, null, null); hinge.Grow(210, 40, 0, null, null);
            Check.Near(hinge.Max, 50, 1e-3f, "a hinge one way"); Check.Near(hinge.Min, 40, 1e-3f, "and the other");
            foreach (var (scale, extra) in new[] { (1f, 0f), (.8f, 0f), (1f, 5f) })
                for (int i = 0; i < 20; i++)
                {
                    var range = i % 2 == 0 ? r : hinge;
                    float az = random.NextSingle() * 360, far = random.NextSingle() * 150;
                    float over = range.Excess(az, far, scale, extra);
                    var (paz, pp) = range.Project(az, far, scale, extra);
                    Check.That(range.Excess(paz, pp, scale, extra) < .01f, "brought in it is in");
                    if (over == 0) Check.That(Math.Abs(pp - far) < .01f && Math.Abs(MathF.Sin((paz - az) * MathF.PI / 360)) * far < .01f, "what is in stays");
                    var (lo, hi) = range.TwistAt(az, far, scale, extra);
                    Check.That(lo <= hi && range.TwistExcess(az, far, (lo + hi) / 2, scale, extra) == 0 && Math.Abs(range.TwistExcess(az, far, hi + 7, scale, extra) - 7) < 1e-3f && Math.Abs(range.TwistExcess(az, far, lo - 7, scale, extra) - 7) < 1e-3f, "a twist past it is told by how much");
                }
        }
        var fold = new JointRange { Fold = true, Kind = JointKind.Hinge }; fold.Grow(77, 130, 0, null, null);
        Check.That(fold.Max == 130, "a fold only folds");
        var copy = fold.Clone(); copy.Reach[0] = 9; Check.That(fold.Reach[0] == 0, "a copy is its own");
        var values = new float[JointRange.Slices]; var known = new bool[JointRange.Slices];
        JointRange.Fill(values, known); Check.That(values.All(v => v == 0), "nothing to fill from");
        (values[2], values[10], known[2], known[10]) = (10, 50, true, true); JointRange.Fill(values, known);
        Check.Near(values[6], 30, 1e-3f, "half way"); Check.Near(values[22], 30, 1e-3f, "and round the back"); Check.Near(values[11], 50 - 40f / 24, 1e-3f, "in proportion");
        Check.That(fold.Way(5) == fold.Ways[0] && fold.Way(92) == fold.Ways[1] && fold.Way(350) == fold.Ways[0] && fold.Way(268) == fold.Ways[3], "in words");
        Check.That(fold.Excess(0, float.NaN) == 0 && fold.TwistExcess(0, 1, float.NaN) == 0, "the unknown is not past it");
    }

    /// <summary>The least move that brings both within reach: none of very many tried moves does it for less.</summary>
    [Test]
    public static void TwoLimbsShareTheLeastMove()
    {
        var random = new Random(3);
        Vector3 Any(float size) => new((random.NextSingle() * 2 - 1) * size, (random.NextSingle() * 2 - 1) * size, (random.NextSingle() * 2 - 1) * size);
        int moved = 0, both = 0;
        for (int i = 0; i < 1500; i++)
        {
            Vector3 a = Any(2), b = Any(2); float ra = .2f + random.NextSingle(), rb = .2f + random.NextSingle();
            if (Vector3.Distance(a, b) > ra + rb - .01f) continue;
            var move = TwoBoneIk.SharedReach(a, ra, b, rb);
            Check.That((a - move).Length() < ra + 1e-3f && (b - move).Length() < rb + 1e-3f, $"both are within reach ({(a - move).Length() - ra}, {(b - move).Length() - rb})");
            if (move == Vector3.Zero) { Check.That(a.Length() <= ra && b.Length() <= rb, "no move only where none is needed"); continue; }
            moved++;
            if (Math.Abs((a - move).Length() - ra) < 1e-3f && Math.Abs((b - move).Length() - rb) < 1e-3f) both++;
            float least = move.Length();
            for (int t = 0; t < 300; t++)
            {
                var other = move * (.9f + random.NextSingle() * .1f) + Any(.02f + .3f * (t % 3));
                Check.That(other.Length() > least - 1e-3f || (a - other).Length() > ra || (b - other).Length() > rb, $"{other} is less than {move}");
            }
        }
        Check.That(moved > 100 && both > 20, $"{moved} moved, {both} by both");
        // The joint of a limb: its bones keep their lengths, whatever the goal.
        for (int i = 0; i < 2000; i++)
        {
            Vector3 root = Any(1), goal = i % 10 == 0 ? root : root + Any(1.5f), pole = i % 7 == 0 ? goal - root : Any(1); float upper = .1f + random.NextSingle(), lower = .1f + random.NextSingle();
            TwoBoneIk.Place(root, upper, lower, goal, pole, out var joint, out var end);
            Check.Near(Vector3.Distance(root, joint), upper, 2e-3f, "the upper"); Check.Near(Vector3.Distance(joint, end), lower, 2e-3f, "the lower");
            float d = Vector3.Distance(root, goal);
            if (d < upper + lower && d > MathF.Abs(upper - lower) + 1e-3f) Check.That(Vector3.Distance(end, goal) < 1e-4f, "within reach it is there");
        }
        for (int i = 0; i < 2000; i++)
        {
            Vector3 from = Vector3.Normalize(Any(1)), to = i % 5 == 0 ? -from : i % 5 == 1 ? Vector3.Normalize(-from + Any(1e-3f)) : Vector3.Normalize(Any(1));
            var turn = BoneTurns.Between(from, to);
            Check.That((Vector3.Transform(from, turn) - to).Length() < 3e-3f && Math.Abs(turn.Length() - 1) < 1e-4f, $"the turn from {from} to {to} leads to {Vector3.Transform(from, turn)}");
        }
    }

    // ---------------------------------------------------------------- limp bodies
    /// <summary>Hips, a chest above, a head, and a thigh.</summary>
    static Skeleton Body() => new(["root", "hips", "chest", "head", "thigh", "hand"], [-1, 0, 1, 2, 1, 2],
    [
        BoneTransform.Identity, new(Quaternion.Identity, new(0, 1, 0)), new(Quaternion.CreateFromAxisAngle(Vector3.UnitX, .2f), new(0, .3f, 0)),
        new(Quaternion.Identity, new(0, .4f, 0)), new(Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI), new(.1f, -.1f, 0)), new(Quaternion.Identity, new(.5f, .2f, 0)),
    ]);

    static RagdollProfile Profile()
    {
        var p = RagdollProfile.Guess(Body(), ["hips", "chest", "head", "thigh"], 60);
        p.Parts[1].Shape = RagdollShape.Box; p.Parts[1].Size = new(.3f, .3f, .2f); p.Parts[1].From = new(0, .2f, 0);
        p.Parts.Find(x => x.Bone == "head").Shape = RagdollShape.Sphere; p.Parts.Find(x => x.Bone == "head").Radius = .12f;
        p.Apart.Add(["hips", "head"]);
        return p;
    }

    [Test]
    public static void ALimpBodyGoesOnAsItMoved()
    {
        var skeleton = Body(); var profile = Profile();
        foreach (float size in new[] { 1f, 1.5f })
        {
            using var physics = new R.CollisionWorld(new R.CollisionLayerPair(1, 2)) { Gravity = R.Vector3.zero };
            using var ragdoll = new Ragdoll(physics, profile, skeleton, 2) { Motion = new(false, 0, 0, 0, 0) };
            Check.That(ragdoll.Parts == 4 && !ragdoll.Built && !ragdoll.Active && !ragdoll.Update(.1f), "not yet");
            Check.That(ragdoll.PartOf(5) == ragdoll.PartOf(2) && ragdoll.PartOf(0) == 0, "a bone without a part goes with the one above");
            // It turned about the upright and went ahead between the two poses.
            const float dt = 1 / 30f, spin = 2;
            var now = Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(.7f) * Matrix4x4.CreateTranslation(3, 10, 0);
            var was = Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(.7f - spin * dt) * Matrix4x4.CreateTranslation(3, 10, -1.5f * dt);
            var model = skeleton.RestModel.ToArray();
            ragdoll.Start(model, now, new(0, 0, .5f), model, was, dt);
            var back = new Matrix4x4[6];
            ragdoll.ToModel(now, back);
            for (int i = 0; i < 6; i++) Check.That((back[i].Translation - model[i].Translation).Length() < 2e-3f, "it begins as it stood");
            Check.Near(ragdoll.Body(0).LinearVelocity.z, 2 - spin * (ragdoll.PlaceOf(0).Translation.X - 3), .02f, "as it went, and as it was thrown"); Check.Near(ragdoll.Body(0).AngularVelocity.y, spin, .02f, "as it turned");
            for (int i = 0; i < 30; i++) { physics.Step(1 / 60f); Check.That(ragdoll.Update(1 / 60f), "it moves"); }
            Check.Near(ragdoll.Age, .5f, 1e-3f, "how long");
            var middle = Vector3.Zero; float mass = 0;
            for (int i = 0; i < 4; i++) { middle += ragdoll.PlaceOf(i).Translation * profile.Parts[i].Mass; mass += profile.Parts[i].Mass; }
            Check.Near((middle / mass).Z, 1, .08f, "its middle goes straight on");
            // A bone keeps to its part, and joints hold.
            ragdoll.ToModel(now, back);
            Check.Near(Vector3.Distance(back[3].Translation, back[2].Translation), .4f, .02f, "the neck holds"); Check.Near(Vector3.Distance(back[5].Translation, back[2].Translation), Vector3.Distance(model[5].Translation, model[2].Translation), 1e-3f, "a hand goes with the chest");
            // Laid over an animation by halves.
            var half = model.ToArray(); ragdoll.BlendInto(now, half, .5f);
            Check.That((half[1].Translation - (back[1].Translation + model[1].Translation) / 2).Length() < 1e-3f, "half way between"); ragdoll.BlendInto(now, half, 1);
            Check.That((half[4].Translation - back[4].Translation).Length() < 1e-5f, "wholly");
            ragdoll.BlendInto(now, half, 0);
        }
    }

    [Test]
    public static void ALimpBodyIsStruckAndComesToRest()
    {
        var skeleton = Body(); var profile = Profile();
        using var physics = new R.CollisionWorld(new R.CollisionLayerPair(1, 2));
        var floor = physics.CreateNode("floor"); floor.layer = 1; floor.AddBox(new R.Vector3(50, 1, 50)); floor.position = new R.Vector3(0, -.5f, 0);
        using var ragdoll = new Ragdoll(physics, profile, skeleton, 2);
        var model = skeleton.RestModel.ToArray();
        var stand = Matrix4x4.CreateTranslation(0, .1f, 0);
        for (int life = 0; life < 2; life++)
        {
            ragdoll.Start(model, stand, default);
            int head = ragdoll.PartOf(3);
            var at = ragdoll.PlaceOf(head).Translation;
            Check.That(ragdoll.Nearest(at) == head, "the part that is hit");
            float mass = profile.Parts[head].Mass;
            ragdoll.Hit(head, new(0, 0, mass * 2), at, .25f);
            Check.Near(ragdoll.Body(head).LinearVelocity.z, 2, .02f, "struck"); Check.Near(ragdoll.Body(0).LinearVelocity.z, .5f, .02f, "and the rest by a share of it");
            int steps = 0;
            while (steps < 800) { physics.Step(1 / 60f); steps++; if (!ragdoll.Update(1 / 60f)) break; }
            Check.That(steps < 760 && !ragdoll.Active && ragdoll.Built, $"it lies still after {steps} steps");
            ragdoll.Lying(3, Vector3.UnitZ, out var hips, out var toHead, out float up);
            Check.That(hips.Y is > -.05f and < .4f && toHead.Z > .8f && MathF.Abs(toHead.Length() - 1) < 1e-4f && toHead.Y == 0, $"thrown forward it lies forward ({hips}, {toHead})");
            Check.That(up < -.6f, $"on its face ({up})");
            var before = new Matrix4x4[6]; ragdoll.ToModel(stand, before);
            for (int i = 0; i < 10; i++) physics.Step(1 / 60f);
            Check.That(!ragdoll.Update(1 / 60f), "nothing moves"); var after = new Matrix4x4[6]; ragdoll.ToModel(stand, after);
            Check.That(before.AsSpan().SequenceEqual(after), "and its pose stays"); ragdoll.Hit(0, Vector3.One, default); ragdoll.Drive(model, 1);
            Check.That(!R.Physics.CheckSphere(R.Vector3.FromNumerics(hips), .5f, 4, R.QueryTriggerInteraction.Ignore), "out of the world");
        }
        // Carried over into the next animation.
        var left = new Matrix4x4[6]; ragdoll.ToModel(stand, left);
        var handover = new PoseHandover(6); Check.That(!handover.Running, "not yet"); handover.Start(skeleton, left, .5f);
        Pose Rest() { var p = new Pose(6); p.FromModel(skeleton.Parents, model); return p; }
        var pose = Rest(); handover.Apply(pose, 0);
        var own = new Pose(6); own.FromModel(skeleton.Parents, left);
        Check.Near(MathF.Abs(Quaternion.Dot(pose.Rotations[2], own.Rotations[2])), 1, 1e-4f, "at first the pose it lay in");
        for (int i = 0; i < 11; i++) { pose = Rest(); handover.Apply(pose, .05f); }
        Check.That(!handover.Running && MathF.Abs(Quaternion.Dot(pose.Rotations[2], Rest().Rotations[2])) > .99999f, "in the end the new one");
    }

    [Test]
    public static void MusclesPullTowardAPose()
    {
        var skeleton = Body(); var profile = Profile();
        using var physics = new R.CollisionWorld(new R.CollisionLayerPair(1, 2)) { Gravity = R.Vector3.zero };
        using var ragdoll = new Ragdoll(physics, profile, skeleton, 2) { SettleTime = 100 };
        // The wanted pose: the thigh swung forward by 25 degrees.
        var bent = skeleton.RestModel.ToArray();
        var turn = Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 25 * MathF.PI / 180));
        var at = bent[4].Translation; bent[4] = bent[4] with { Translation = Vector3.Zero } * turn; bent[4].Translation = at;
        float Bend() { var m = new Matrix4x4[6]; ragdoll.ToModel(Matrix4x4.Identity, m); var hips = BoneTransform.FromMatrix(m[1]).Rotation; var thigh = BoneTransform.FromMatrix(m[4]).Rotation;
            var rest = BoneTransform.FromMatrix(skeleton.RestModel[4]).Rotation; return 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(Quaternion.Conjugate(hips) * thigh, rest)))) * 180 / MathF.PI; }
        ragdoll.Start(skeleton.RestModel, Matrix4x4.Identity, default);
        for (int i = 0; i < 60; i++) { ragdoll.Drive(bent, 1, 8); physics.Step(1 / 60f); ragdoll.Update(1 / 60f); }
        Check.Near(Bend(), 25, 2, "the joint is where the pose has it");
        for (int i = 0; i < 90; i++) { ragdoll.Drive(skeleton.RestModel, 1, 8); physics.Step(1 / 60f); if (!ragdoll.Update(1 / 60f)) break; }
        Check.Near(Bend(), 0, 2.5f, "and back");
        ragdoll.Drive(bent, 0);
    }

    [Test]
    public static void MistakesInAProfileAreNamed()
    {
        var skeleton = Body();
        using var physics = new R.CollisionWorld();
        void Refused(Action<RagdollProfile> spoil, string what)
        {
            var p = Profile(); spoil(p);
            try { new Ragdoll(physics, p, skeleton, 2); } catch (Exception e) when (e is InvalidDataException) { return; }
            throw new TestFailure(what);
        }
        Refused(p => p.Parts.Clear(), "no parts"); Refused(p => p.Parts[2].Parent = "tail", "a parent that is none"); Refused(p => p.Parts.Reverse(), "a child before its parent");
        Refused(p => p.Apart.Add(["hips"]), "half a pair"); Refused(p => p.Apart.Add(["hips", "tail"]), "a pair with none"); Refused(p => p.Parts[2].Bone = "tail", "a bone that is none");
        foreach (string text in new[] { "", "null", "[]", "{\"Parts\": 3}", "{\"Parts\": [{\"Shape\": \"Cone\"}]}" })
        {
            bool refused = false;
            try { RagdollProfile.Parse(text, "x.ragdoll.json"); } catch (InvalidDataException e) { refused = e.Message.StartsWith("x.ragdoll.json"); }
            Check.That(refused, $"'{text}' is refused by name");
        }
    }

    /// <summary>A twist at a small swing, where the edge that way was seen to twist less.</summary>
    [Test]
    public static void ARangeHoldsATwistNearItsCentre()
    {
        var random = new Random(6);
        for (int round = 0; round < 500; round++)
        {
            var r = new JointRange { Kind = JointKind.Ball };
            var reached = new bool[JointRange.Slices]; var twisted = new bool[JointRange.Slices];
            int k = random.Next(JointRange.Slices); float way = k * 360f / JointRange.Slices, far = 40 + random.NextSingle() * 60;
            r.Grow(way, far, random.NextSingle() * 20 - 10, reached, twisted);
            float near = far * random.NextSingle() * .49f, twist = random.NextSingle() * 120 - 60;
            r.Grow(way, near, twist, reached, twisted);
            Check.That(r.TwistExcess(way, near, twist) < .01f, $"{twist} at {near} of {far}: over by {r.TwistExcess(way, near, twist)}");
            Check.That(Math.Max(r.CentreTwistHi, -r.CentreTwistLo) < 125, "and not far more");
        }
    }
}
