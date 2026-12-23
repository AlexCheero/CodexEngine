using System.Numerics;
using CodexECS;
using CodexEngine.Cameras;
using CodexEngine.Commands;
using CodexEngine.Diagnostics;
using CodexEngine.Numbers;
using CodexEngine.Runtime.Entities;
using CodexEngine.Spatial;

namespace CodexEngine.Tests;

/// <summary>The small general tools: hashes and draws, the grid, the entity table, the console, the debug shapes, the sight.</summary>
static class GeneralToolsTests
{
    enum Draw : uint { First = 1, Second = 2 }
    struct Here : IComponent { public int Value; }

    [Test]
    public static void SeedRandomDrawsAsSystemRandom()
    {
        var ours = new SeedRandom(1);
        foreach (int seed in new[] { 0, 1, -7, int.MinValue, 123456789 })
        {
            ours.Reset(seed);
            var theirs = new Random(seed);
            for (int i = 0; i < 200; i++)
                Check.That(i % 2 == 0 ? ours.NextSingle() == theirs.NextSingle() : ours.Next(1000) == theirs.Next(1000), $"seed {seed}, draw {i}");
        }
    }

    [Test]
    public static void HashesAreStable()
    {
        Check.That(Hashing.Text("") == 0xCBF29CE484222325UL && Hashing.Bytes([]) == 0xCBF29CE484222325UL, "nothing hashed");
        Check.That(Hashing.Bytes([(byte)'a', 0]) == Hashing.Text("a"), "text as its code units' bytes");
        Check.That(Hashing.Roll(1, 2, 3, Draw.First) == Hashing.Of(Hashing.Of(Hashing.Of(1UL, 2), 3), 1u) && Hashing.Roll(1, 2, 3, Draw.First) != Hashing.Roll(1, 2, 3, Draw.Second), "the purpose's number");
        for (int i = 0; i < 1000; i++)
        {
            float unit = Hashing.Unit(5, (uint)i, i, Draw.First);
            int range = Hashing.Range(5, (uint)i, i, Draw.Second, -3, 4);
            Check.That(unit >= 0 && unit < 1 && range >= -3 && range < 4, "in range");
        }
    }

    [Test]
    public static void GridFindsNeighbours()
    {
        var world = new EcsWorld();
        var grid = new EntityGrid(2);
        var ids = new int[600];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = world.Create();
            world.Add(ids[i], new Here());
            grid.Add(ids[i], new Vector3(i % 30 - 15, 0, i / 30 - 10), world.GetById(ids[i]).Val);
        }
        grid.Seal(world, 0);
        int near = 0, gone = 0;
        foreach (int e in grid.Within(Vector2.Zero, 3)) if (new Vector2(grid.At(e).X, grid.At(e).Z).Length() <= 3) near++;
        Check.That(near == 29, $"29 whole points within 3 of the origin ({near})");
        world.Delete(ids[0]);
        for (int e = 0; e < grid.Count; e++) if (grid.Id(e) == 0) gone++;
        Check.That(gone == 1, "one that has gone reads as nobody");
    }

    [Test]
    public static void HandlesTellTheirState()
    {
        var world = new EcsWorld();
        int id = world.Create();
        world.Add(id, new Here { Value = 1 });
        var handle = world.GetById(id);
        Check.That(handle.GetId() == id && !handle.IsNull() && default(Entity).IsNull() && world.Live(handle) == id && world.Live(default) == 0, "alive");
        world.DeleteRow<Here>(id);
        Check.That(world.Live(handle) == 0, "gone");
    }

    sealed class Later : ConsoleCommands
    {
        int waiting;
        public Later()
        {
            Add("give", "give <thing>", "a thing", (a, o) => o.Add("gave " + a[0]), "hand");
            Add("goto", "goto", "elsewhere, after a tick", (_, _) => waiting++);
            Add("break", "break", "throws", (_, _) => throw new InvalidOperationException("no"));
        }
        public override int Pending => waiting;
        public override void Collect(List<string> into) { for (; waiting > 0; waiting--) into.Add("there"); }
        protected override IEnumerable<string> Options(ConsoleCommand command) => command.Name == "give" ? ["red_ball", "red_box", "hat"] : [];
    }

    [Test]
    public static void ConsoleRunsLines()
    {
        var session = new ConsoleSession(new Later(), greeting: null) { Paused = true };
        void Enter(string line) { session.Line = line; session.Submit(); }
        Enter("HAND hat"); Enter("nothing"); Enter("break"); Enter("goto");
        Check.That(string.Join("|", session.Output) == "> HAND hat|gave hat|> nothing|unknown command 'nothing' (help lists them)|> break|break failed: no|> goto|" + session.PausedNote, string.Join("|", session.Output));
        session.AfterTick();
        Check.That(session.Output[^1] == "there" && session.Commands.Pending == 0, "the answer after the tick");
        session.Recall(-1); Check.That(session.Line == "goto", "the last line");
        session.Recall(-1); Check.That(session.Line == "break", "the one before");
        session.Recall(1); session.Recall(1); Check.That(session.Line == "", "past the newest");
        session.Line = "gi"; session.Complete(); Check.That(session.Line == "give ", "the only command");
        session.Line = "give Red B"; session.Complete(); Check.That(session.Line == "give red_ball", "the first of two");
        session.Complete(); Check.That(session.Line == "give red_box", "the next");
        Enter("cls"); Check.That(session.Output.Count == 0, "emptied");
    }

    [Test]
    public static void DebugShapesRunOut()
    {
        var shapes = new DebugShapes();
        shapes.AddLine(default, Vector3.One, DebugColor.Red);
        shapes.AddBox(-Vector3.One, Vector3.One, DebugColor.Green, 1);
        shapes.AddSphere(default, 2, DebugColor.Blue, 2, onTop: true);
        shapes.AddText(default, "here", DebugColor.White, 1);
        Check.That(shapes.Lines.Length == 1 + 12 + 72 && shapes.Labels.Length == 1, $"{shapes.Lines.Length} lines");
        foreach (ref readonly var line in shapes.Lines[13..]) Check.Near(line.A.Length(), 2, 1e-4f, "on the sphere");
        shapes.Drawn(.5f); Check.That(shapes.Lines.Length == 84 && shapes.Labels.Length == 1, "the frame's own gone");
        shapes.Drawn(.6f); Check.That(shapes.Lines.Length == 72 && shapes.Labels.Length == 0, "the second's gone");
        shapes.On = false; shapes.AddCross(default, 1, DebugColor.White); shapes.Drawn(1);
        Check.That(shapes.Lines.Length == 0, "off, and all run out");
        shapes.On = true;
        for (int i = 0; i < 200; i++) shapes.AddCapsule(default, Vector3.UnitY * i, 1, DebugColor.Grey);
        shapes.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) shapes.AddCapsule(default, Vector3.UnitY * i, 1, DebugColor.Grey);
        shapes.Drawn(1);
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "nothing allocated once warm");
    }

    [Test]
    public static void SightStaysNearTheView()
    {
        var sight = new InertialSight(27, .03f);
        sight.Follow(-Vector3.UnitZ, 1 / 60f, 1);
        var look = Vector3.Normalize(new Vector3(.5f, 0, -1));
        sight.Follow(look, 1 / 60f, 1);
        Check.Near(sight.Offset.Length(), .03f * MathF.Tan(.5f), 1e-5f, "on the rim after a quick turn");
        for (int i = 0; i < 120; i++) sight.Follow(look, 1 / 60f, 1);
        Check.Near(Vector3.Dot(sight.Dir, look), 1, 1e-5f, "caught up");
    }

    [Test]
    public static void ClocksParse()
    {
        Check.That(!SectionClock.ParseFrames(null, out _, out _), "not asked for");
        Check.That(SectionClock.ParseFrames("120,30", out int warm, out int count) && warm == 120 && count == 30, "both");
        Check.That(SectionClock.ParseFrames("yes", out warm, out count) && warm == 600 && count == 600, "neither");
        var clock = new SectionClock("a", "b") { On = true };
        clock.Start(); clock.Lap(1);
        Check.That(clock.Ms[0] == 0 && clock.Ms[1] >= 0, "to its section");
    }
}
