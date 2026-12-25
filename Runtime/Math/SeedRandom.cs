namespace CodexEngine.Numbers;

/// <summary>
/// The sequence <c>new System.Random(seed)</c> draws (.NET's seeded generator: Knuth's subtractive method, as its
/// <c>Net5CompatSeedImpl</c> runs it), in an object that is seeded again instead of made again: what is worked out from a seed
/// whenever it is needed (how a person is dressed, what a room holds) takes one generator for all and allocates nothing.
/// <see cref="NextSingle"/> and <see cref="Next(int)"/> give what <c>System.Random</c>'s do for the same seed, draw for draw.
/// </summary>
public sealed class SeedRandom
{
    readonly int[] seeds = new int[56];
    int next, nextP;

    public SeedRandom(int seed = 0) => Reset(seed);

    /// <summary>Starts the sequence of <c>new System.Random(seed)</c> again.</summary>
    public void Reset(int seed)
    {
        var s = seeds;
        Array.Clear(s);
        int subtraction = seed == int.MinValue ? int.MaxValue : Math.Abs(seed);
        int mj = 161803398 - subtraction;
        s[55] = mj;
        int mk = 1, ii = 0;
        for (int i = 1; i < 55; i++)
        {
            if ((ii += 21) >= 55) ii -= 55;
            s[ii] = mk;
            mk = mj - mk;
            if (mk < 0) mk += int.MaxValue;
            mj = s[ii];
        }
        for (int k = 1; k < 5; k++)
            for (int i = 1; i < 56; i++)
            {
                int n = i + 30;
                if (n >= 55) n -= 55;
                s[i] -= s[1 + n];
                if (s[i] < 0) s[i] += int.MaxValue;
            }
        next = 0; nextP = 21;
    }

    int Sample()
    {
        int a = next, b = nextP;
        if (++a >= 56) a = 1;
        if (++b >= 56) b = 1;
        int value = seeds[a] - seeds[b];
        if (value == int.MaxValue) value--;
        if (value < 0) value += int.MaxValue;
        seeds[a] = value;
        next = a; nextP = b;
        return value;
    }

    double NextDouble() => Sample() * (1.0 / int.MaxValue);

    /// <summary>As <c>System.Random.NextSingle</c> for a seeded generator.</summary>
    public float NextSingle()
    {
        // (a draw next to 1 rounds up to it: the library draws again)
        float f;
        do f = (float)NextDouble(); while (f >= 1f);
        return f;
    }

    /// <summary>As <c>System.Random.Next(max)</c> for a seeded generator: 0 .. max - 1.</summary>
    public int Next(int max) => (int)(NextDouble() * max);
}
