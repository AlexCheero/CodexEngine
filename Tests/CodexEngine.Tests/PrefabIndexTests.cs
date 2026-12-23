using CodexEngine.Editor;

namespace CodexEngine.Tests;

/// <summary>What the palette's tree shows of a project's prefabs.</summary>
static class PrefabIndexTests
{
    static readonly string[] keys = ["Models/Street/bench/oak", "Models/Street/bench/steel", "Models/Street/lamp/oak_lamp", "Props/box", "loose"];
    static string Shown(PrefabIndex index) => string.Join(" ", index.Lines.Select(l => new string('.', l.Depth) + l.Name + (l.Key == null ? $":{l.Count}" : "")));

    [Test]
    public static void FoldersOpenAndTheSearchOpensAll()
    {
        var index = new PrefabIndex(keys);
        Check.That(Shown(index) == "Models:3 Props:1 loose", Shown(index));
        index.Toggle("Models"); index.Toggle("Models/Street");
        Check.That(Shown(index) == "Models:3 .Street:3 ..bench:2 ..lamp:1 Props:1 loose", Shown(index));
        index.Search = "OAK street";
        Check.That(Shown(index) == "Models:2 .Street:2 ..bench:1 ...oak ..lamp:1 ...oak_lamp", Shown(index));
        index.Files = false;
        Check.That(Shown(index) == "Models:2 .Street:2 ..bench:1 ..lamp:1", Shown(index));
        index.Search = ""; index.Files = true;
        Check.That(Shown(index) == "Models:3 .Street:3 ..bench:2 ..lamp:1 Props:1 loose", "as it was before the search: " + Shown(index));
        Check.That(index.Opened.Count == 2 && index.Has("Props/box") && !index.Has("Props"), "what is open, and what there is");
    }

    [Test]
    public static void WhatIsFoundIsBelowTheChosenFolder()
    {
        var index = new PrefabIndex(keys) { At = "Models/Street/bench" };
        Check.That(index.Found.SequenceEqual(["Models/Street/bench/oak", "Models/Street/bench/steel"]), "a folder's own");
        index.Search = "steel";
        Check.That(index.Found.Count == 1, "and of them what is looked for");
        index.At = "";
        index.Search = "";
        Check.That(index.Found.Count == keys.Length, "all");
        // (a folder is no beginning of a name)
        Check.That(new PrefabIndex(["Prop/a", "Props/b"]) { At = "Prop" }.Found.SequenceEqual(["Prop/a"]), "Prop is not Props");
    }

    [Test]
    public static void LinesAreKeptUntilSomethingChanges()
    {
        var index = new PrefabIndex(Enumerable.Range(0, 5000).Select(i => $"Models/{i % 50}/{i}"));
        index.Toggle("Models");
        _ = index.Lines.Count;
        long before = GC.GetAllocatedBytesForCurrentThread();
        int seen = 0;
        for (int frame = 0; frame < 1000; frame++) seen += index.Lines[frame % 40].Count + index.Found.Count;
        Check.That(seen > 0 && GC.GetAllocatedBytesForCurrentThread() == before, "a frame that changes nothing makes nothing");
    }
}
