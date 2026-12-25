using CodexECS;

namespace CodexEngine.Tests;

/// <summary>The containers the ECS is made of, against the framework's own.</summary>
static class EcsCollectionTests
{
    static void Same(BitMask mask, SortedSet<int> set)
    {
        var bits = new List<int>(); foreach (int bit in mask) bits.Add(bit);
        Check.That(bits.SequenceEqual(set) && mask.SetBitsCount == set.Count && mask.Length == (set.Count == 0 ? 0 : set.Max + 1), $"bits, count and length ({mask.SetBitsCount} of {set.Count}, {mask.Length})");
    }

    [Test]
    public static void ABitMaskIsASetOfNumbers()
    {
        var random = new Random(1);
        for (int round = 0; round < 40; round++)
        {
            int range = round % 2 == 0 ? 70 : 400;
            var a = new BitMask(); var b = new BitMask(); var x = new SortedSet<int>(); var y = new SortedSet<int>();
            for (int i = 0; i < 60; i++)
            {
                int bit = random.Next(range);
                if (random.Next(3) > 0) { a.Set(bit); x.Add(bit); } else { a.Unset(bit); x.Remove(bit); }
                if (random.Next(3) > 0) { bit = random.Next(range); b.Set(bit); y.Add(bit); }
                Check.That(a.Check(bit) == x.Contains(bit), "a bit");
            }
            Same(a, x); Same(b, y);
            Check.That(a.Intersects(in b) == x.Overlaps(y) && a.ExclusivePass(in b) == !x.Overlaps(y) && a.InclusivePass(in b) == x.IsSupersetOf(y), "against another");
            var union = a.Duplicate(); union.Set(in b); Same(union, [.. x.Union(y)]); Same(a, x);
            Check.That(union.InclusivePass(in a) && union.InclusivePass(in b), "a union holds both");
            var rest = union.Duplicate(); rest.Unset(in b); Same(rest, [.. x.Except(y)]);
            var again = new BitMask([.. x.Reverse()]); Check.That(again.MasksEquals(in a) && again.GetMaskHash() == a.GetMaskHash() && BitMask.MaskComparer.Equals(a, again), "equal whatever the order");
            for (int from = -1; from < range + 2; from += 7) { var next = x.Where(v => v >= from).DefaultIfEmpty(-1).First(); Check.That(a.GetNextSetBit(from) == next, "the next set bit"); }
            Same(a.And(range + 5), [.. x, range + 5]); Same(a.AndNot(x.Max), [.. x.Where(v => v != x.Max)]); Same(a.And(1, 2), [.. x, 1, 2]); Same(a.AndNot(1, 2), [.. x.Except([1, 2])]);
            a.Clear(); Same(a, []); a.Copy(in b); Same(a, y);
        }
        var edges = new BitMask(63, 64, 127, 0); Same(edges, [0, 63, 64, 127]); edges.Unset(127); Same(edges, [0, 63, 64]); edges.Unset(64); Same(edges, [0, 63]); edges.Unset(-1); edges.Set(-1); edges.Unset(5000); Same(edges, [0, 63]);
        Check.That(!edges.Check(-1) && !edges.Check(5000) && default(BitMask).GetMaskHash() == 0 && !default(BitMask).Check(0), "outside of it");
    }

    [Test]
    public static void BitsAreFoundInHardwareAsByHand()
    {
        var random = new Random(2);
        for (int i = 0; i < 20_000; i++)
        {
            ulong word = i < 64 ? 1UL << i : i == 64 ? 0 : (ulong)random.NextInt64() >> random.Next(64) << random.Next(64);
            int low = 64, high = -1, count = 0; for (int b = 0; b < 64; b++) if ((word >> b & 1) != 0) { if (low == 64) low = b; high = b; count++; }
            Check.That(Bits.TrailingZeros(word) == low && Bits.HighestSetBit(word) == high && Bits.PopCount(word) == count, $"{word:x}");
        }
    }

    [Test]
    public static void ASparseSetIsADictionaryOfNumbers()
    {
        var random = new Random(3); var set = new SparseSet<string>(); var model = new Dictionary<int, string>();
        for (int i = 0; i < 4000; i++)
        {
            int at = random.Next(700);
            if (model.ContainsKey(at)) { if (random.Next(2) == 0) { set.RemoveAt(at); model.Remove(at); } else { set[at] = model[at] = "x" + i; } }
            else { set.Add(at, "v" + i); model[at] = "v" + i; }
            Check.That(set.Length == model.Count && set.ContainsIdx(at) == model.ContainsKey(at), "who is in");
        }
        var seen = new Dictionary<int, string>(); foreach (var (at, value) in set) seen.Add(at, value);
        Check.That(seen.Count == model.Count && model.All(m => seen[m.Key] == m.Value && set[m.Key] == m.Value), "all of them");
        for (int i = 0; i < set.Length; i++) Check.That(set.GetIdx(i) == i && seen.ContainsValue(set.GetNthValue(i)), "in a row");
        var copy = new SparseSet<string>(1000); copy.Add(900, "old"); copy.Copy(in set); Check.That(copy.Length == set.Length && !copy.ContainsIdx(900) && model.All(m => copy[m.Key] == m.Value), "a copy is only what it copied");
        var small = new SparseSet<string>(); small.Copy(in set); Check.That(model.All(m => small[m.Key] == m.Value), "into a smaller one");
        bool thrown = false; int none = Enumerable.Range(0, 700).First(i => !model.ContainsKey(i)); try { _ = set[none]; } catch (IndexOutOfRangeException) { thrown = true; }
        Check.That(thrown && !set.ContainsIdx(-1) && !set.ContainsIdx(99999), "who is not");
        set.Clear(); Check.That(set.Length == 0 && model.Keys.All(k => !set.ContainsIdx(k)), "cleared");
        var fast = new SparseSet<int>(8); fast.GetOrAddFast(3) = 5; fast.AddFast(4) = 6; Check.That(fast.GetOrAddFast(3) == 5 && fast[4] == 6 && fast.Length == 2, "the fast ways"); fast.ClearFast(); Check.That(fast.Length == 0 && !fast.ContainsIdx(3), "empty at once");
    }

    [Test]
    public static void ListsAndBuffers()
    {
        var list = new SimpleList<int>(); var model = new List<int>(); var random = new Random(4);
        for (int i = 0; i < 500; i++) if (model.Count > 0 && random.Next(3) == 0) { int at = random.Next(model.Count); list.SwapRemoveAt(at); model[at] = model[^1]; model.RemoveAt(model.Count - 1); } else { list.Add(i); model.Add(i); }
        Check.That(list.Length == model.Count && Enumerable.Range(0, model.Count).All(i => list[i] == model[i]), "a list");
        var copy = new SimpleList<int>(); copy.Copy(in list); list.Clear(); Check.That(copy.Length == model.Count && list.Length == 0 && copy[0] == model[0], "a copy of it");
        var ids = new IdBuffer(2); foreach (int id in new[] { 5, 3, 5, 9, 3, 1 }) ids.Add(id);
        ids.Sort(); ids.Distinct(); Check.That(ids.Count == 4 && ids[0] == 1 && ids[1] == 3 && ids[2] == 5 && ids[3] == 9, "sorted, once each");
        ids.RemoveAt(1); ids.Swap(0, 2); Check.That(ids.Count == 3 && ids[0] == 9 && ids[1] == 5 && ids[2] == 1, "taken out in order"); ids.Clear(); Check.That(ids.Count == 0, "cleared");
        var keys = new KeyBuffer(1); keys.Add(long.MaxValue); keys.Add(-3); keys.Add(8); keys.Sort(); Check.That(keys.Count == 3 && keys[0] == -3 && keys[2] == long.MaxValue, "keys");
    }

    [Test]
    public static void SubscriptionsAreFoundByWhatTheyNeed()
    {
        // (the tree of subsets finds what trying each one would)
        var random = new Random(6); var graph = new ComponentsSetMatchGraph(); var masks = new List<BitMask>();
        for (int i = 0; i < 120; i++) { var mask = new BitMask(); for (int k = random.Next(1, 5); k > 0; k--) mask.Set(random.Next(9)); graph.Subscribe(in mask, _ => { }); if (!masks.Any(m => m.MasksEquals(in mask))) masks.Add(mask); }
        var found = new List<ComponentsSetMatchGraph.Node>();
        for (int i = 0; i < 400; i++)
        {
            var now = new BitMask(); for (int k = random.Next(9); k > 0; k--) now.Set(random.Next(9));
            graph.CollectMatches(in now, found); Check.That(found.Count == masks.Count(m => now.InclusivePass(in m)) && found.All(n => now.InclusivePass(in n.RequiredMask)), "all that hold");
            var before = now.Duplicate(); before.Unset(random.Next(9)); before.Unset(random.Next(9));
            graph.CollectNewMatches(in before, in now, found); Check.That(found.Count == masks.Count(m => now.InclusivePass(in m) && !before.InclusivePass(in m)), "those that hold only now");
        }
    }
}
