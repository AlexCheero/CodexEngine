using CodexEngine.Numbers;

namespace CodexEngine.Tests;

/// <summary>Cells known by their state alone: a walk comes back to the same cell, whichever way it takes.</summary>
static class LatticeStateTests
{
    static readonly LatticeState start = new(new(0x1234, 0x5678), new(0x9ABC, 0xDEF0));

    [Test]
    public static void EveryWayToACellGivesItsState()
    {
        Check.That(start.East.West == start && start.North.South == start, "there and back");
        Check.That(start.East.South == start.South.East, "round a corner");
        var at = start;
        for (int i = 0; i < 37; i++) at = at.East;
        for (int i = 0; i < 21; i++) at = at.North;
        Check.That(at == start.Step(37, 0).Step(0, -21) && at == start.Step(37, -21), "one by one, or in one leap");
        Check.That(at.Step(-37, 21) == start, "and the leap back");
    }

    [Test]
    public static void NeighboursAgreeOnTheirCorner()
    {
        for (int bits = 1; bits <= 3; bits++)
        {
            int size = 1 << bits;
            var corner = start.Corner(bits);
            Check.That(corner.PhaseX(bits) == 0 && corner.PhaseZ(bits) == 0, "a corner is the first of its block");
            for (int z = 0; z < size; z++) for (int x = 0; x < size; x++) Check.That(corner.Step(x, z).Corner(bits) == corner, "all cells of a block have the same corner");
            Check.That(corner.Step(size, 0).Corner(bits) != corner, "the next block has its own");
        }
    }

    [Test]
    public static void NumbersAreTheCellsOwn()
    {
        Check.That(start.Hash(1) == start.East.West.Hash(1) && start.Hash(1) != start.Hash(2) && start.Hash(1) != start.East.Hash(1), "by the state and the purpose");
        double sum = 0;
        var at = start;
        for (int i = 0; i < 4096; i++, at = at.East) { float u = at.Unit(3); Check.That(u is >= 0 and < 1, "0 to 1"); sum += u; }
        Check.That(Math.Abs(sum / 4096 - .5) < .03, "evenly spread along a row");
        HashStream a = start.Stream(4), b = start.Stream(4);
        for (int i = 0; i < 100; i++) { int n = a.Between(2, 5); Check.That(n is >= 2 and <= 5 && n == b.Between(2, 5), "a stream can be drawn again"); }
    }
}
