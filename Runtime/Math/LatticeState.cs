using System.Runtime.CompilerServices;

namespace CodexEngine.Numbers;

/// <summary>
/// The place of a cell in an endless grid, without coordinates: a generator's state for each axis. A step east or west (south or north) takes the
/// state of this cell alone and gives its neighbour's, so a world made of these needs no seed for the whole and no number that grows with the
/// way from the start: what a cell holds is a hash of its state (<see cref="Hash"/>).
/// <para>Steps along the two axes do not disturb each other and each can be taken back, so every way to a cell gives the same state: what
/// was left is found again. Each axis is a full-period linear congruential generator of 128 bits: its cells repeat after 2^128 of them.</para>
/// <para>The low <c>k</c> bits of such a generator go through all their values in a fixed order of 2^k steps. So a cell knows where it lies in
/// a block of 2^k cells (<see cref="PhaseX"/>), and finds the block's corner: shapes larger than a cell (<see cref="Corner"/>).</para>
/// </summary>
public readonly record struct LatticeState(UInt128 X, UInt128 Z)
{
    static readonly UInt128 A = new(0x2360ED051FC65DA4UL, 0x4385DF649FCCF645UL), C = new(0x5851F42D4C957F2DUL, 0x14057B7EF767814FUL), Back = Inverse(A);

    // Newton's method: each round doubles how many low bits are right.
    static UInt128 Inverse(UInt128 a)
    {
        UInt128 x = a;
        for (int i = 0; i < 7; i++) x = unchecked(x * (2 - a * x));
        return x;
    }

    static UInt128 Ahead(UInt128 s) => unchecked(s * A + C);
    static UInt128 Behind(UInt128 s) => unchecked((s - C) * Back);

    /// <summary>The neighbour toward +X.</summary>
    public LatticeState East => new(Ahead(X), Z);
    /// <summary>The neighbour toward -X.</summary>
    public LatticeState West => new(Behind(X), Z);
    /// <summary>The neighbour toward +Z.</summary>
    public LatticeState South => new(X, Ahead(Z));
    /// <summary>The neighbour toward -Z.</summary>
    public LatticeState North => new(X, Behind(Z));

    /// <summary>The cell this many steps away, one step after another.</summary>
    public LatticeState Step(int x, int z)
    {
        UInt128 a = X, b = Z;
        for (; x > 0; x--) a = Ahead(a);
        for (; x < 0; x++) a = Behind(a);
        for (; z > 0; z--) b = Ahead(b);
        for (; z < 0; z++) b = Behind(b);
        return new(a, b);
    }

    /// <summary>64 bits of this cell for one purpose: the same on every machine, unlike its neighbours'.</summary>
    public ulong Hash(uint salt)
    {
        ulong h = Hashing.Of((ulong)X, salt);
        h = Hashing.Mix(h ^ (ulong)(X >> 64));
        h = Hashing.Mix(h + (ulong)Z);
        return Hashing.Mix(h ^ (ulong)(Z >> 64));
    }

    /// <summary>A number in [0, 1) of this cell for one purpose.</summary>
    public float Unit(uint salt) => (Hash(salt) >> 40) / 16777216f;

    /// <summary>A sequence of random numbers of this cell for one purpose.</summary>
    public HashStream Stream(uint salt) => new(Hash(salt));

    /// <summary>How many steps east of its block's west side the cell lies, in blocks of 2^<paramref name="bits"/> cells. Up to 2^bits steps of work: for small blocks.</summary>
    public int PhaseX(int bits) => Phase(X, bits);
    /// <summary>The same southward from the block's north side.</summary>
    public int PhaseZ(int bits) => Phase(Z, bits);
    /// <summary>The cell in the north-west corner of this one's block.</summary>
    public LatticeState Corner(int bits) => Step(-PhaseX(bits), -PhaseZ(bits));

    static int Phase(UInt128 state, int bits)
    {
        uint mask = (1u << bits) - 1, low = (uint)state & mask, at = 0, a = (uint)A, c = (uint)C;
        int steps = 0;
        for (; at != low; steps++) at = unchecked(at * a + c) & mask;
        return steps;
    }

    public bool Equals(LatticeState other) => X == other.X && Z == other.Z;
    public override int GetHashCode() => (int)(Hash(0) >> 32);
}

/// <summary>Random numbers one after another out of one hash (SplitMix64): a struct, so a cell's contents take no generator object. Pass it by <c>ref</c>.</summary>
public struct HashStream(ulong seed)
{
    ulong at = seed;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong Bits() => Hashing.Mix(at += 0x9E3779B97F4A7C15UL);
    /// <summary>In [0, 1).</summary>
    public float Unit() => (Bits() >> 40) / 16777216f;
    public float Range(float from, float to) => from + (to - from) * Unit();
    /// <summary>0 to <paramref name="count"/> - 1.</summary>
    public int Next(int count) => (int)((Bits() >> 33) % (ulong)count);
    /// <summary>From <paramref name="from"/> to <paramref name="to"/>, both possible.</summary>
    public int Between(int from, int to) => from + Next(to - from + 1);
    public bool Chance(float share) => Unit() < share;
}
