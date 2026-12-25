using CodexECS;

namespace CodexEngine.Tests;

/// <summary>
/// Every <c>filter.ForEach</c> the generator writes (1 to 4 types, the last 0 to all of them read only), over full and broken pages,
/// whole and in batches: which pool goes to which argument, and that each entity is seen once.
/// </summary>
static class EcsForEachTests
{
    struct E1 : IComponent { public long V; }
    struct E2 : IComponent { public long V; }
    struct E3 : IComponent { public long V; }
    struct E4 : IComponent { public long V; }

    /// <summary>Adds the entity's id times the argument's number to what it may write, and sums all it saw, each by its own weight.</summary>
    struct Job :
        IForEach<E1>,
        IForEachRead1<E1>,
        IForEach<E1, E2>,
        IForEachRead1<E1, E2>,
        IForEachRead2<E1, E2>,
        IForEach<E1, E2, E3>,
        IForEachRead1<E1, E2, E3>,
        IForEachRead2<E1, E2, E3>,
        IForEachRead3<E1, E2, E3>,
        IForEach<E1, E2, E3, E4>,
        IForEachRead1<E1, E2, E3, E4>,
        IForEachRead2<E1, E2, E3, E4>,
        IForEachRead3<E1, E2, E3, E4>,
        IForEachRead4<E1, E2, E3, E4>
    {
        public long Sum; public int Seen;
        void IForEach<E1>.Run(int id, ref E1 e1) { Seen++; Sum += e1.V * 1; e1.V += id * 1L; }
        void IForEachRead1<E1>.Run(int id, in E1 e1) { Seen++; Sum += e1.V * 1; }
        void IForEach<E1, E2>.Run(int id, ref E1 e1, ref E2 e2) { Seen++; Sum += e1.V * 1 + e2.V * 10; e1.V += id * 1L; e2.V += id * 2L; }
        void IForEachRead1<E1, E2>.Run(int id, ref E1 e1, in E2 e2) { Seen++; Sum += e1.V * 1 + e2.V * 10; e1.V += id * 1L; }
        void IForEachRead2<E1, E2>.Run(int id, in E1 e1, in E2 e2) { Seen++; Sum += e1.V * 1 + e2.V * 10; }
        void IForEach<E1, E2, E3>.Run(int id, ref E1 e1, ref E2 e2, ref E3 e3) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100; e1.V += id * 1L; e2.V += id * 2L; e3.V += id * 3L; }
        void IForEachRead1<E1, E2, E3>.Run(int id, ref E1 e1, ref E2 e2, in E3 e3) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100; e1.V += id * 1L; e2.V += id * 2L; }
        void IForEachRead2<E1, E2, E3>.Run(int id, ref E1 e1, in E2 e2, in E3 e3) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100; e1.V += id * 1L; }
        void IForEachRead3<E1, E2, E3>.Run(int id, in E1 e1, in E2 e2, in E3 e3) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100; }
        void IForEach<E1, E2, E3, E4>.Run(int id, ref E1 e1, ref E2 e2, ref E3 e3, ref E4 e4) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100 + e4.V * 1000; e1.V += id * 1L; e2.V += id * 2L; e3.V += id * 3L; e4.V += id * 4L; }
        void IForEachRead1<E1, E2, E3, E4>.Run(int id, ref E1 e1, ref E2 e2, ref E3 e3, in E4 e4) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100 + e4.V * 1000; e1.V += id * 1L; e2.V += id * 2L; e3.V += id * 3L; }
        void IForEachRead2<E1, E2, E3, E4>.Run(int id, ref E1 e1, ref E2 e2, in E3 e3, in E4 e4) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100 + e4.V * 1000; e1.V += id * 1L; e2.V += id * 2L; }
        void IForEachRead3<E1, E2, E3, E4>.Run(int id, ref E1 e1, in E2 e2, in E3 e3, in E4 e4) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100 + e4.V * 1000; e1.V += id * 1L; }
        void IForEachRead4<E1, E2, E3, E4>.Run(int id, in E1 e1, in E2 e2, in E3 e3, in E4 e4) { Seen++; Sum += e1.V * 1 + e2.V * 10 + e3.V * 100 + e4.V * 1000; }
    }

    delegate void Whole(ref Job job);
    delegate void Part(EcsFilter.Batch batch, ref Job job);

    [Test]
    public static void EveryLoopGivesEachArgumentItsOwnPool()
    {
        var world = new EcsWorld();
        var filter = world.Filter().With<E1>().With<E2>().With<E3>().With<E4>().Build();
        ComponentsPool<E1> p1 = world.GetComponentsPool<E1>(); ComponentsPool<E2> p2 = world.GetComponentsPool<E2>();
        ComponentsPool<E3> p3 = world.GetComponentsPool<E3>(); ComponentsPool<E4> p4 = world.GetComponentsPool<E4>();
        var ids = new List<int>();
        // 700 in a row fill pages; after them every third lacks a component.
        for (int i = 0; i < 1000; i++)
        {
            int id = world.Create();
            world.Add(id, new E1()); world.Add(id, new E2()); world.Add(id, new E3());
            if (i < 700 || i % 3 != 0) { world.Add(id, new E4()); ids.Add(id); }
        }
        long[] Row(int id) => [p1[id].V, p2[id].V, p3[id].V, p4[id].V];

        void Look(int types, int read, Whole whole, Part part)
        {
            for (int batched = 0; batched < 2; batched++)
            {
                foreach (int id in ids) { p1[id].V = id + 1; p2[id].V = id * 2 + 1; p3[id].V = id * 3 + 1; p4[id].V = id * 4 + 1; }
                long sum = ids.Sum(id => Row(id).Take(types).Select((v, k) => v * (long)Math.Pow(10, k)).Sum());
                var job = new Job();
                if (batched == 0) whole(ref job);
                else for (int b = 0; b < filter.BatchCount(3); b++) part(filter.BatchAt(b, 3), ref job);
                string what = $"{types} types, {read} read{(batched == 1 ? ", in batches" : "")}";
                Check.That(job.Seen == ids.Count && job.Sum == sum, $"{what}: saw {job.Seen} of {ids.Count}, {job.Sum} of {sum}");
                foreach (int id in ids)
                {
                    var row = Row(id);
                    for (int k = 0; k < 4; k++) Check.That(row[k] == id * (k + 1L) + 1 + (k < types - read ? id * (k + 1L) : 0), $"{what}: component {k + 1} of {id} is {row[k]}");
                }
            }
        }

        Look(1, 0, (ref Job job) => filter.ForEach(p1, ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, ref job));
        Look(1, 1, (ref Job job) => filter.ForEach(p1.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1.AsReader(), ref job));
        Look(2, 0, (ref Job job) => filter.ForEach(p1, p2, ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2, ref job));
        Look(2, 1, (ref Job job) => filter.ForEach(p1, p2.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2.AsReader(), ref job));
        Look(2, 2, (ref Job job) => filter.ForEach(p1.AsReader(), p2.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1.AsReader(), p2.AsReader(), ref job));
        Look(3, 0, (ref Job job) => filter.ForEach(p1, p2, p3, ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2, p3, ref job));
        Look(3, 1, (ref Job job) => filter.ForEach(p1, p2, p3.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2, p3.AsReader(), ref job));
        Look(3, 2, (ref Job job) => filter.ForEach(p1, p2.AsReader(), p3.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2.AsReader(), p3.AsReader(), ref job));
        Look(3, 3, (ref Job job) => filter.ForEach(p1.AsReader(), p2.AsReader(), p3.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1.AsReader(), p2.AsReader(), p3.AsReader(), ref job));
        Look(4, 0, (ref Job job) => filter.ForEach(p1, p2, p3, p4, ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2, p3, p4, ref job));
        Look(4, 1, (ref Job job) => filter.ForEach(p1, p2, p3, p4.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2, p3, p4.AsReader(), ref job));
        Look(4, 2, (ref Job job) => filter.ForEach(p1, p2, p3.AsReader(), p4.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2, p3.AsReader(), p4.AsReader(), ref job));
        Look(4, 3, (ref Job job) => filter.ForEach(p1, p2.AsReader(), p3.AsReader(), p4.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1, p2.AsReader(), p3.AsReader(), p4.AsReader(), ref job));
        Look(4, 4, (ref Job job) => filter.ForEach(p1.AsReader(), p2.AsReader(), p3.AsReader(), p4.AsReader(), ref job), (EcsFilter.Batch batch, ref Job job) => batch.ForEach(p1.AsReader(), p2.AsReader(), p3.AsReader(), p4.AsReader(), ref job));
    }
}
