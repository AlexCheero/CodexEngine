using CodexEngine.Rendering;
using CodexEngine.Rendering.Frame;
using CodexECS;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>Which numbers the pieces of a moving object get. No device: the table is never made.</summary>
static class PieceMotionTests
{
    static readonly Matrix Stood = Matrix.CreateTranslation(3, 0, 5), Walked = Matrix.CreateTranslation(3.1f, 0, 5);

    static Matrix[] Pose(float swing) => [Matrix.Identity, Matrix.CreateTranslation(0, 1, 0), Matrix.CreateRotationX(swing) * Matrix.CreateTranslation(0, 1, .2f)];

    [Test]
    public static void PiecesThatKeepTheirPlaceShareTheBodysNumber()
    {
        var motion = new ObjectMotion();
        var body = new PieceMovers();
        motion.Begin();
        motion.Track(body, Pose(0), Stood);
        Check.That(body.Numbers.ToArray().All(n => n == 0), "what is new stands still");
        motion.Begin();
        motion.Track(body, Pose(.3f), Walked);
        Check.That(body.Numbers[0] == 1 && body.Numbers[1] == 1, "the body and what is fixed to it have one number");
        Check.That(body.Numbers[2] == 2, "the arm that swings has its own");
        motion.Track(body, Pose(.3f), Walked);
        Check.That(motion.Count == 2, "asked again in a frame, nothing is added");
        motion.Begin();
        motion.Track(body, Pose(.6f), Walked);
        Check.That(body.Numbers[0] == 0 && body.Numbers[2] == 1, "a standing body whose arm swings: the arm alone");
        motion.Begin();
        motion.Track(body, Pose(.6f), Matrix.CreateTranslation(300, 0, 0));
        Check.That(motion.Count == 0, "one that was put elsewhere is new");
    }

    [Test]
    public static void ARowIsWholeOrNone()
    {
        var motion = new ObjectMotion();
        var crowd = new PieceMovers();
        motion.Begin();
        Check.That(motion.TrackRow(crowd, Pose(0), Stood) == 0, "new");
        motion.Begin();
        Check.That(motion.TrackRow(crowd, Pose(0), Walked) == 1 && motion.Count == 3, "one number a piece");
        motion.Begin();
        Check.That(motion.TrackRow(crowd, Pose(0), Walked) == 0 && motion.Count == 0, "still");
        // A table with less room than the object has pieces.
        var many = new Mover[ObjectMotion.Capacity - 1];
        for (int frame = 0; frame < 2; frame++)
        {
            motion.Begin();
            for (int i = 0; i < many.Length; i++) motion.Track(ref many[i], System.Numerics.Matrix4x4.CreateTranslation(i, frame * .1f, 0));
            // (in the first frame the others are new and take no room)
            Check.That(motion.TrackRow(crowd, Pose(frame), Stood) == (frame == 0 ? 1 : 0), frame == 0 ? "there is room" : "no room for all of it: none");
        }
    }

    [Test]
    public static void FollowingAllocatesNothingOnceWarm()
    {
        var motion = new ObjectMotion();
        var body = new PieceMovers();
        Matrix[] a = Pose(0), b = Pose(.3f);
        for (int i = 0; i < 4; i++) { motion.Begin(); motion.Track(body, i % 2 == 0 ? a : b, Stood); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) { motion.Begin(); motion.Track(body, i % 2 == 0 ? a : b, Stood); }
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "no allocation");
    }

    [Test]
    public static void ExtrasAddTheirPassesAndNoneIsTheDefault()
    {
        static string List(PipelineAsset asset)
        {
            var world = new EcsWorld();
            world.SetService(new FrameContext());
            world.SetService(new Cameras.CameraTarget { Width = 100, Height = 100 });
            return string.Join(" ", new PipelineHost(world, asset).Pipeline.Registrations.Select(r => r.System.GetType().Name));
        }
        Check.That(List(StockFrame.Default(FrameExtras.None)) == List(StockFrame.Default()), "no extras: the same list");
        Check.That(List(StockFrame.Default(FrameExtras.Motion)).Contains("FrameBeginPass MotionPass LightClusterPass"), "motion goes before what is lit");
    }
}
