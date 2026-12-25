using System.Numerics;
using CodexECS;

namespace CodexEngine.Tests;

struct ModelA : IComponent { public int Value; public static ModelA Default => new() { Value = 11 }; }
struct ModelB : IComponent { public long Value; public int More; }
struct ModelC : IComponent { public Vector3 Value; }
struct ModelTag : IComponent { }
struct ModelOwned : IComponent
{
    public int Handle;
    public static int Freed;
    static void Cleanup(ref ModelOwned owned) { if (owned.Handle != 0) Freed++; owned = default; }
}
struct ModelCopied : IComponent
{
    public int[] Items;
    static void Init(ref ModelCopied made) => made.Items ??= [7];
    static void Copy(in ModelCopied from, ref ModelCopied to) => to.Items = (int[])from.Items?.Clone();
}

/// <summary>
/// The world against the plainest thing that does the same: a dictionary of entities to dictionaries of values. Whatever the
/// storage is, these are the promises of Docs/Modularity.md, 4.1 (G1 to G4, G7, G10, G11).
/// </summary>
static class EcsModelTests
{
    sealed class Model
    {
        public readonly SortedDictionary<int, Dictionary<Type, object>> Entities = new();
        public Model Copy() { var copy = new Model(); foreach (var (id, of) in Entities) copy.Entities[id] = new(of); return copy; }
        public IEnumerable<int> With(Type[] with, Type[] without) => Entities.Where(e => with.All(e.Value.ContainsKey) && !without.Any(e.Value.ContainsKey)).Select(e => e.Key);
    }

    static readonly (Type[] With, Type[] Without, Func<EcsWorld, EcsFilter> Make)[] filters =
    [
        ([typeof(ModelA)], [], w => w.Filter().With<ModelA>().Build()),
        ([typeof(ModelA), typeof(ModelB)], [], w => w.Filter().With<ModelA>().With<ModelB>().Build()),
        ([typeof(ModelA)], [typeof(ModelTag)], w => w.Filter().With<ModelA>().Without<ModelTag>().Build()),
        ([typeof(ModelTag), typeof(ModelOwned)], [typeof(ModelB)], w => w.Filter().With<ModelTag>().With<ModelOwned>().Without<ModelB>().Build()),
        ([], [typeof(ModelA)], w => w.Filter().Without<ModelA>().Build()),
    ];

    static void Same(EcsWorld world, EcsFilter[] made, Model model, string when)
    {
        Check.That(world.EntitiesCount == model.Entities.Count, $"{when}: {world.EntitiesCount} entities, {model.Entities.Count} in the model");
        foreach (var (id, of) in model.Entities)
        {
            Check.That(world.IsIdValid(id) && world.IsEntityValid(world.GetById(id)), $"{when}: {id} lives");
            void One<T>(Func<T> now) { bool has = of.TryGetValue(typeof(T), out object value); Check.That(world.Have<T>(id) == has && (!has || now == null || now().Equals(value)), $"{when}: {typeof(T).Name} of {id}"); }
            One(() => world.Get<ModelA>(id)); One(() => world.Get<ModelB>(id)); One(() => world.Get<ModelC>(id)); One(() => world.Get<ModelOwned>(id)); One<ModelTag>(null);
        }
        for (int i = 0; i < made.Length; i++)
        {
            var expected = model.With(filters[i].With, filters[i].Without).ToList();
            var seen = new List<int>(); foreach (int id in made[i]) seen.Add(id);
            Check.That(seen.SequenceEqual(expected), $"{when}: filter {i} gives its entities in the order of their slots");
            Check.That(made[i].EntitiesCount == expected.Count && made[i].IsEmpty == (expected.Count == 0) && made[i].First() == (expected.Count == 0 ? -1 : expected[0]), $"{when}: filter {i}'s count and first");
            var paged = new List<int>(); foreach (var c in made[i].Chunks()) { Check.That(c.Mask != 0 && c.Count == BitOperations.PopCount(c.Mask) && c.Full == (c.Count == 64), "a page"); for (ulong m = c.Mask; m != 0; m &= m - 1) paged.Add(c.Base + BitOperations.TrailingZeroCount(m)); }
            Check.That(paged.SequenceEqual(expected), $"{when}: filter {i} by pages");
            var batched = new List<int>(); int counted = 0;
            for (int b = 0; b < made[i].BatchCount(3); b++) { var batch = made[i].BatchAt(b, 3); counted += batch.Count(); foreach (int id in batch) batched.Add(id); }
            Check.That(batched.SequenceEqual(expected) && counted == expected.Count, $"{when}: filter {i} by batches");
            int start = expected.Count == 0 ? 5 : expected[expected.Count / 2];
            var from = new List<int>(); foreach (int id in made[i].From(start)) from.Add(id);
            Check.That(from.SequenceEqual(expected.Where(id => id >= start)) && made[i].FirstFrom(start) == (from.Count == 0 ? -1 : from[0]), $"{when}: filter {i} from {start}");
        }
    }

    static void Step(EcsWorld world, Model model, Random random, List<Entity> gone)
    {
        int Any() => model.Entities.Count == 0 ? 0 : model.Entities.Keys.ElementAt(random.Next(model.Entities.Count));
        void Put<T>(int id, T value)
        {
            var of = model.Entities[id];
            if (of.ContainsKey(typeof(T))) world.Get<T>(id) = value; else world.Add(id, value);
            of[typeof(T)] = value;
        }
        void Drop<T>(int id)
        {
            var of = model.Entities[id];
            Check.That(world.TryRemove<T>(id) == of.Remove(typeof(T)), "TryRemove says whether it had one");
            if (of.Count == 0 && world.IsDead(id)) model.Entities.Remove(id);   // (its last component takes the entity along)
        }
        int id = Any();
        switch (id == 0 ? 0 : random.Next(12))
        {
            case 0 or 1:
                int made = world.Create();
                Check.That(made > 0 && !model.Entities.ContainsKey(made), "a new entity has a slot of its own");
                model.Entities[made] = new(); Put(made, new ModelA { Value = random.Next() });
                break;
            case 2:
                var mask = new BitMask(ComponentMeta<ModelA>.Id, ComponentMeta<ModelTag>.Id, ComponentMeta<ModelC>.Id);
                model.Entities[world.CreateWithComponents(in mask)] = new() { [typeof(ModelA)] = new ModelA { Value = 11 }, [typeof(ModelTag)] = default(ModelTag), [typeof(ModelC)] = default(ModelC) };
                break;
            case 3:
                var handle = world.GetById(id); world.Delete(id); model.Entities.Remove(id); gone.Add(handle);
                break;
            case 4: Put(id, new ModelB { Value = random.NextInt64(), More = 3 }); break;
            case 5: Put(id, new ModelC { Value = new(random.Next(100), 0, 1) }); break;
            case 6: if (!model.Entities[id].ContainsKey(typeof(ModelTag))) { world.Add<ModelTag>(id); model.Entities[id][typeof(ModelTag)] = default(ModelTag); } break;
            case 7: Put(id, new ModelOwned { Handle = random.Next(1, 99) }); break;
            case 8: Drop<ModelA>(id); break;
            case 9: Drop<ModelTag>(id); break;
            case 10: Drop<ModelOwned>(id); break;
            case 11: Drop<ModelB>(id); break;
        }
    }

    [Test]
    public static void RandomChangesMatchAPlainModel()
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            var random = new Random(seed); var world = new EcsWorld(); var model = new Model(); var gone = new List<Entity>();
            var made = filters.Select(f => f.Make(world)).ToArray();
            for (int i = 0; i < 6000; i++) { Step(world, model, random, gone); if (i % 500 == 0) Same(world, made, model, $"seed {seed}, step {i}"); }
            Same(world, made, model, $"seed {seed}, at the end");
            Check.That(gone.Count > 100 && gone.All(e => !world.IsEntityValid(e)), "a handle to what was deleted never comes back to life, whoever has its slot");
        }
    }

    [Test]
    public static void AStateBringsEverythingBack()
    {
        int[] ids = [ComponentMeta<ModelA>.Id, ComponentMeta<ModelB>.Id, ComponentMeta<ModelC>.Id, ComponentMeta<ModelTag>.Id, ComponentMeta<ModelOwned>.Id];
        var random = new Random(5); var world = new EcsWorld(); var model = new Model(); var gone = new List<Entity>();
        var made = filters.Select(f => f.Make(world)).ToArray();
        var pool = new WorldStatePool();
        for (int round = 0; round < 6; round++)
        {
            for (int i = 0; i < 1500; i++) Step(world, model, random, gone);
            var then = model.Copy(); var state = new WorldState(pool);
            world.CaptureState(state, ids);
            Check.That(world.LiveAliveWords.SequenceEqual(state.AliveWords) && world.LiveVersions.SequenceEqual(state.Versions), "the live views are what a capture copies");
            foreach (int id in ids) Check.That(world.LiveMembershipWords(id).SequenceEqual(state.MembershipWords(id)), "and who has what");
            for (int i = 0; i < 1500; i++) Step(world, model, random, gone);
            world.RestoreState(state);
            Same(world, made, then, $"round {round}, restored");
            var elsewhere = new EcsWorld(); elsewhere.RestoreState(state);
            Same(elsewhere, filters.Select(f => f.Make(elsewhere)).ToArray(), then, $"round {round}, into another world");
            var bytes = new byte[state.SerializedSize];
            Check.That(state.Serialize(bytes) == bytes.Length, "as many bytes as it said");
            var read = new WorldState(); var third = new EcsWorld();
            Check.That(read.Deserialize(bytes, third), "it reads its own bytes");
            third.RestoreState(read);
            Same(third, filters.Select(f => f.Make(third)).ToArray(), then, $"round {round}, over bytes");
            for (int cut = 0; cut < bytes.Length; cut += Math.Max(1, bytes.Length / 40)) Check.That(!new WorldState().Deserialize(bytes.AsSpan(0, cut), new EcsWorld()), "half a state is refused");
            model = then; state.Release();
        }
        // (the newest capture of a page stays for the next one to share; the one before it is free once its state lets go)
        WorldState one = new(pool), two = new(pool); world.CaptureState(one, ids);
        foreach (int id in model.Entities.Keys.Where(k => world.Have<ModelA>(k))) world.Get<ModelA>(id).Value++;
        world.CaptureState(two, ids); one.Release(); two.Release();
        Check.That(pool.LiveBytes >= 0 && pool.FreePages > 0 && pool.FreeBytes > 0 && pool.PagesMade > 0, "released pages wait for the next capture");
        pool.Trim(); Check.That(pool.FreePages == 0, "or go");
    }

    [Test]
    public static void ValuesAloneComeBackToWhoIsStillThere()
    {
        var world = new EcsWorld(); int[] ids = [ComponentMeta<ModelA>.Id, ComponentMeta<ModelTag>.Id];
        int kept = world.Create(), dead = world.Create(), outside = world.Create();
        foreach (int id in new[] { kept, dead, outside }) { world.Add(id, new ModelA { Value = id }); world.Add(id, new ModelB { Value = id }); }
        world.Add<ModelC>(kept); world.Add<ModelC>(dead);
        var state = new WorldState(); world.CaptureState(state, ids, ComponentMeta<ModelC>.Id);
        world.Get<ModelA>(kept).Value = -1; world.Get<ModelB>(kept).Value = -1; world.Get<ModelA>(outside).Value = -1; world.Add<ModelTag>(kept);
        world.Delete(dead); int later = world.Create(); world.Add(later, new ModelA { Value = 500 });
        world.RestoreValues(state);
        Check.That(world.Get<ModelA>(kept).Value == kept && !world.Have<ModelTag>(kept), "a listed component is as it was, and one it did not have is gone");
        Check.That(world.Get<ModelB>(kept).Value == -1 && world.Get<ModelA>(outside).Value == -1, "what is not listed or not in scope is left alone");
        Check.That(world.Get<ModelA>(later).Value == 500, "who came since stays, in whatever slot");
        bool refused = false; try { world.RestoreState(state); } catch (EcsException) { refused = true; }
        Check.That(refused, "a scoped state is not a whole world");
    }

    [Test]
    public static void ReferencesHoldWhileTheWorldGrows()
    {
        var world = new EcsWorld(); int first = world.Create(); world.Add(first, new ModelA { Value = 1 });
        ref var held = ref world.Get<ModelA>(first);
        for (int i = 0; i < 20_000; i++) world.Add(world.Create(), new ModelA { Value = i });
        held.Value = 77;
        Check.That(world.Get<ModelA>(first).Value == 77, "storage never moves");
    }

    [Test]
    public static void DeletesWaitForTheLoop()
    {
        var world = new EcsWorld(); for (int i = 0; i < 300; i++) world.Add<ModelA>(world.Create());
        var filter = world.Filter().With<ModelA>().Build(); int seen = 0;
        foreach (int id in filter) { world.Delete(id); world.Delete(id); Check.That(world.IsIdValid(id) && world.IsLocked, "alive until the loop ends"); seen++; }
        Check.That(seen == 300 && world.EntitiesCount == 0 && !world.IsLocked, "all of them, then none");
    }

    [Test]
    public static void ComponentsHaveTheirOwnDefaultsCleanupAndCopy()
    {
        var world = new EcsWorld(); int a = world.Create(), b = world.Create();
        world.Add<ModelA>(a); Check.That(world.Get<ModelA>(a).Value == 11, "its static Default");
        world.Add<ModelCopied>(a); Check.That(world.Get<ModelCopied>(a).Items is [7], "its static Init");
        world.CopyComponent<ModelCopied>(a, b); world.Get<ModelCopied>(b).Items[0] = 8;
        Check.That(world.Get<ModelCopied>(a).Items[0] == 7, "its static Copy makes one of its own");
        world.CopyComponent<ModelCopied>(a, b); Check.That(world.Get<ModelCopied>(b).Items is [7], "over one that is there too");
        world.CopyComponent<ModelA>(a, b); Check.That(world.Get<ModelA>(b).Value == 11, "the rest are assigned");

        int before = ModelOwned.Freed;
        world.Add(a, new ModelOwned { Handle = 1 }); world.Remove<ModelOwned>(a); Check.That(ModelOwned.Freed == before + 1, "removed");
        world.Add(a, new ModelOwned { Handle = 1 }); world.Replace(a, new ModelOwned { Handle = 2 }); Check.That(ModelOwned.Freed == before + 2 && world.Get<ModelOwned>(a).Handle == 2, "replaced");
        world.Delete(a); Check.That(ModelOwned.Freed == before + 3, "deleted with its entity");
        world.Add(b, new ModelOwned { Handle = 1 }); var state = new WorldState(); int c = world.Create();
        world.CaptureState(state, [ComponentMeta<ModelA>.Id]); world.Delete(c); c = world.Create(); world.Add(c, new ModelOwned { Handle = 4 });
        world.RestoreState(state); Check.That(ModelOwned.Freed == before + 4 && world.Get<ModelOwned>(b).Handle == 1, "dropped by a restore, where its entity is another");
        Check.That(ComponentMeta<ModelTag>.IsTag && !ComponentMeta<ModelA>.IsTag && ComponentMapping.GetTypeForId(ComponentMeta<ModelA>.Id) == typeof(ModelA), "what is known of a type");
    }

    [Test]
    public static void ByTypeAtRunTime()
    {
        var world = new EcsWorld(); int id = world.Create();
        world.Add_Dynamic(typeof(ModelA), id); world.Add_Dynamic(typeof(ModelB), id, new ModelB { Value = 5 }); world.Set_Dynamic(typeof(ModelB), id, new ModelB { Value = 6 });
        Check.That(world.Get<ModelA>(id).Value == 11 && world.Get<ModelB>(id).Value == 6, "added and set");
        var types = new HashSet<Type>(); world.GetTypesForId(id, types); Check.That(types.SetEquals([typeof(ModelA), typeof(ModelB)]), "listed");
        Check.That(world.DebugEntity(id, true).Contains("ModelB") && world.DebugEntity(0) == "null entity" && world.DebugEntity(-1) == "negative entity" && world.DebugEntity(9999) == "dead entity", "described");
        world.Remove_Dynamic(typeof(ModelA), id); Check.That(!world.Have<ModelA>(id), "removed");
        var mask = new BitMask(ComponentMeta<ModelA>.Id, ComponentMeta<ModelB>.Id); world.AddComponents(id, in mask);
        Check.That(world.Have(in mask, id) && world.HaveAny(in mask, id) && world.Get<ModelB>(id).Value == 6, "what it had is kept");
        int copy = world.Create(); world.CopyComponents(in mask, id, copy); Check.That(world.Get<ModelB>(copy).Value == 6, "copied by mask");
        world.RemoveAll<ModelB>(); Check.That(!world.HasAny<ModelB>() && world.HasAny<ModelA>() && world.GetFirst<ModelA>().Value == 11, "from everyone");
        world.RemoveAll<ModelA>(); Check.That(world.EntitiesCount == 0, "and who has nothing left goes");
    }

    [Test]
    public static void SeveralOfOneComponent()
    {
        var world = new EcsWorld(); int id = world.Create();
        for (int i = 0; i < 4; i++) world.AddMultiple(id, new ModelB { Value = i });
        var all = world.GetMultiple<ModelB>(id);
        Check.That(all.Count == 4 && all.Length == 4 && world.HaveMultiple<ModelB>(id) && world.Get<ModelB>(id).Value == 0, "the first is the component itself");
        long sum = 0; foreach (ref var one in world.GetMultiple<ModelB>(id)) { sum += one.Value; one.Value += 10; }
        Check.That(sum == 6 && world.GetMultiple<ModelB>(id)[3].Value == 13, "by ref");
        int twin = world.Create(); world.CopyComponent<ModelB>(id, twin); Check.That(world.Get<ModelB>(twin).Value == 10, "a copy");
        world.RemoveMultiple<ModelB>(id, 2); Check.That(world.GetMultiple<ModelB>(id).Count == 3, "one of them");
        world.RemoveMultiple<ModelB>(id); Check.That(world.Get<ModelB>(id).Value is 11 or 13 && world.GetMultiple<ModelB>(id).Count == 2, "the first, and another takes its place");
        world.RemoveMultiple<ModelB>(id); Check.That(!world.HaveMultiple<ModelB>(id) && world.Have<ModelB>(id), "one is one again");
        world.Add<ModelTag>(id); world.AddMultiple(id, new ModelB()); world.RemoveAllMultiple<ModelB>(id); Check.That(!world.Have<ModelB>(id) && world.Have<ModelTag>(id), "all of them");
        bool thrown = false; try { _ = world.GetMultiple<ModelB>(twin)[5]; } catch (ArgumentOutOfRangeException) { thrown = true; }
        Check.That(thrown, "past the last");
    }

    [Test]
    public static void ReactionsRunOnceForWhatStillHolds()
    {
        var world = new EcsWorld(); int added = 0, removed = 0, matched = 0, both = 0; long last = 0;
        var adds = world.Filter().With<AddReact<ModelB>>().Build(); var removes = world.Filter().With<RemoveReact<ModelB>>().Build(); var matches = world.Filter().With<MatchReact>().Build();
        world.SubscribeOnAdd<ModelB>(w => { foreach (int _ in adds) added++; });
        world.SubscribeOnRemove<ModelB>(w => { foreach (int id in removes) { removed++; last = w.Get<RemoveReact<ModelB>>(id).removedComponent.Value; } });
        world.SubscribeOnComponentsSetMatch(new BitMask(ComponentMeta<ModelA>.Id, ComponentMeta<ModelB>.Id), w => { foreach (int _ in matches) matched++; });
        world.SubscribeOnComponentsSetMatch(new BitMask(ComponentMeta<ModelA>.Id, ComponentMeta<ModelB>.Id, ComponentMeta<ModelTag>.Id), w => both++);
        int a = world.Create(), b = world.Create();
        world.Lock(); world.Add(a, new ModelB { Value = 9 }); world.Add<ModelA>(a); world.Add(b, new ModelB { Value = 4 }); Check.That(added == 0, "not under the lock"); world.Unlock();
        Check.That(added == 2 && matched == 1 && both == 0, $"after it ({added}, {matched}, {both})");
        world.Add<ModelTag>(a); world.FlushReactives(); Check.That(both == 1 && matched == 1, "only the set that is complete now");
        var mask = new BitMask(ComponentMeta<ModelA>.Id, ComponentMeta<ModelB>.Id, ComponentMeta<ModelTag>.Id); int c = world.CreateWithComponents(in mask); world.FlushReactives();
        Check.That(added == 3 && matched == 2 && both == 2, "made whole counts too");
        world.Lock(); world.Remove<ModelB>(a); world.Remove<ModelB>(b); world.Unlock();
        Check.That(removed == 2 && last is 9 or 4 && world.IsDead(b) && !world.IsDead(a), "removed, with the value it had; the empty one goes after its callback");
        world.Lock(); world.Add<ModelB>(a); world.Delete(a); world.Unlock(); Check.That(added == 3 && world.IsDead(a), "one that dies first is not told of");
        world.RemoveAll<ModelB>(); world.FlushReactives(); Check.That(removed == 3 && world.IsIdValid(c), "removed from all");
        Check.That(!world.HasAny<AddReact<ModelB>>() && !world.HasAny<RemoveReact<ModelB>>() && !world.HasAny<MatchReact>(), "nothing of it stays");
    }

    [Test]
    public static void ATreeIsWalkedMovedAndDeletedWhole()
    {
        var random = new Random(3); var world = new EcsWorld(); var parents = new Dictionary<int, int>(); var ids = new int[150];
        world.CreateConsecutive(ids, default); foreach (int id in ids) { world.Add<ModelA>(id); parents[id] = 0; }
        for (int i = 1; i < 150; i++) Check.That(ids[i] == ids[i - 1] + 1 || (ids[i - 1] & 63) == 63 || i % 64 == 0, "neighbouring slots");
        bool Under(int id, int top) { for (; id != 0; id = parents[id]) if (id == top) return true; return false; }
        for (int i = 0; i < 2000; i++)
        {
            int child = ids[random.Next(150)], parent = ids[random.Next(150)];
            if (Under(parent, child)) continue;
            if (random.Next(8) == 0) { world.Detach(child); parents[child] = 0; } else { world.SetParent(child, parent); parents[child] = parent; }
        }
        foreach (int id in ids)
        {
            var children = new List<int>(); foreach (int c in world.ChildrenOf(id)) children.Add(c);
            Check.That(world.ParentOf(id) == parents[id] && world.ChildCount(id) == children.Count && children.ToHashSet().SetEquals(ids.Where(c => parents[c] == id)), "parents and children");
            var below = new HashSet<int>(); foreach (int c in world.DescendantsOf(id)) below.Add(c);
            Check.That(below.SetEquals(ids.Where(c => c != id && Under(c, id))) && world.RootOf(id) == ids.Single(r => parents[r] == 0 && Under(id, r)), "all below");
        }
        int top = ids.First(id => world.ChildCount(id) > 1); var gone = ids.Where(id => Under(id, top)).ToHashSet();
        world.Delete(top); Check.That(ids.All(id => world.IsDead(id) == gone.Contains(id)), "what is below goes with it, and nothing else");
    }

    [Test]
    public static void CommandsPlayBackBySortKey()
    {
        var world = new EcsWorld(); int a = world.Create(), b = world.Create(), dead = world.Create(); world.Add<ModelA>(a); world.Add<ModelA>(b); world.Add<ModelA>(dead); world.Add<ModelTag>(b);
        var commands = new EntityCommandBuffer(world); Check.That(commands.IsEmpty, "empty");
        commands.Set(a, new ModelA { Value = 2 }, 20); commands.Set(a, new ModelA { Value = 1 }, 10); commands.Remove<ModelTag>(b, 5); commands.Remove<ModelTag>(a, 5);
        commands.Add(a, new ModelA { Value = 99 }, 30); commands.Add<ModelTag>(a, default, 6);
        var made = commands.Create(7); commands.Add(made, new ModelB { Value = 42 }, 8); commands.Set(dead, new ModelA { Value = 13 }, 9); var handle = world.GetById(dead); world.Delete(dead);
        commands.Playback();
        Check.That(world.Get<ModelA>(a).Value == 2, "the last set by key, and Add leaves a value that is there");
        Check.That(world.Have<ModelTag>(a) && !world.Have<ModelTag>(b) && world.GetFirst<ModelB>().Value == 42 && !world.IsEntityValid(handle) && !world.Have<ModelA>(dead) && commands.IsEmpty && world.EntitiesCount == 3, "the rest");
        commands.Remove<ModelA>(b); commands.Delete(a); commands.Playback(); Check.That(world.EntitiesCount == 1 && world.Have<ModelB>(world.Filter().With<ModelB>().Build().First()), "one lane in order");
    }

    /// <summary>A rollback on one peer must not show: what is done again after a restore gives the handles it gave the first time.</summary>
    [Test]
    public static void ChangesMadeAgainGiveTheSameHandles()
    {
        var world = new EcsWorld();
        world.Add(world.Create(), new Position3());
        var state = new WorldState();
        world.CaptureState(state, [ComponentMeta<Position3>.Id]);
        // (well over a page of 64 slots, so that pages unused at the capture take part)
        List<Entity> Change()
        {
            var ids = new List<int>();
            for (int i = 0; i < 300; i++) { ids.Add(world.Create()); world.Add(ids[^1], new Position3()); }
            for (int i = 0; i < 300; i += 2) world.Delete(ids[i]);
            var made = new List<Entity>();
            for (int i = 0; i < 200; i++) { int id = world.Create(); world.Add(id, new Position3()); made.Add(world.GetById(id)); }
            return made;
        }
        var first = Change();
        for (int again = 0; again < 3; again++)
        {
            world.RestoreState(state);
            Check.That(first.All(e => !world.IsEntityValid(e)), "handles of what was undone are dead");
            Check.That(Change().SequenceEqual(first), $"the same handles, time {again + 2}");
        }
    }

    struct Position3 : IComponent { public float X, Y, Z; }

    struct First : IComponent { public int Value; }
    struct Second : IComponent { public long Value; }
    struct Third : IComponent { public byte Value; }

    /// <summary>One state captured with other components each time: each is found where it now stands, and one left out is not found.</summary>
    [Test]
    public static void AStateFindsTheComponentsOfItsLastCapture()
    {
        var world = new EcsWorld(); int id = world.Create();
        world.Add(id, new First { Value = 1 }); world.Add(id, new Second { Value = 2 }); world.Add(id, new Third { Value = 3 });
        int a = ComponentMeta<First>.Id, b = ComponentMeta<Second>.Id, c = ComponentMeta<Third>.Id;
        var state = new WorldState();
        foreach (int[] ids in new int[][] { [a, b, c], [c, a], [b], [c, b, a], [a, b, c] })
        {
            world.CaptureState(state, ids);
            for (int again = 0; again < 2; again++)
                foreach (int one in new[] { a, b, c, 1 << 20, -1 }) Check.That(state.IndexOf(one) == Array.IndexOf(ids, one), $"{one} in {string.Join(", ", ids)}");
            if (ids.Contains(b)) Check.That(state.Payload<Second>(b, id >> 6)[id & 63].Value == 2, "its value");
        }
    }
}
