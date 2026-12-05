using CodexECS;

namespace CodexEngine.Tests;

/// <summary>ComponentsPool.Reserve: adds of a reserved component allocate nothing, also after the world grows.</summary>
static class PoolReserveTests
{
    struct Mark : IComponent
    {
        public int Tick;
        public long Owner;
    }

    struct Other : IComponent
    {
        public int Value;
    }

    /// <summary>
    /// Entities spread over many pages take a component one by one: unreserved, a value array is allocated as the first owner lands
    /// in each 256 slots; reserved, none, and none after the world grows; values read back and survive a remove and a re-add.
    /// </summary>
    [Test]
    public static void ReservedAddsAllocateNothing()
    {
        long Adds(bool reserve, out bool valuesRight)
        {
            var world = new EcsWorld();
            var ids = new List<int>();
            for (int i = 0; i < 5000; i++) { int id = world.Create(); world.Add(id, new Other { Value = i }); ids.Add(id); }
            var pool = world.GetComponentsPool<Mark>();
            if (reserve) pool.Reserve();
            Check.That(pool.Reserved == reserve, "Reserved tells whether Reserve was called");
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < ids.Count; i += 7) world.Add(ids[i], new Mark { Tick = i, Owner = -i });
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            // Growth: more entities than the world had room for; the growth itself may allocate, the adds after it may not.
            for (int i = 0; i < 20000; i++) { int id = world.Create(); world.Add(id, new Other { Value = i }); ids.Add(id); }
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 5000; i < ids.Count; i += 5) world.Add(ids[i], new Mark { Tick = i, Owner = -i });
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            valuesRight = true;
            for (int i = 0; i < ids.Count; i++)
            {
                bool has = i < 5000 ? i % 7 == 0 : (i - 5000) % 5 == 0;
                if (world.Have<Mark>(ids[i]) != has || has && (pool[ids[i]].Tick != i || pool[ids[i]].Owner != -i)) valuesRight = false;
            }
            world.Remove<Mark>(ids[0]);
            world.Add(ids[0], new Mark { Tick = 99 });
            if (pool[ids[0]].Tick != 99) valuesRight = false;
            return bytes;
        }
        long plain = Adds(false, out bool plainRight);
        long reserved = Adds(true, out bool reservedRight);
        Check.That(plainRight && reservedRight, "every entity has the mark it was given, with its values");
        Check.That(plain > 0, $"unreserved adds over many pages allocate value arrays ({plain} B)");
        Check.That(reserved == 0, $"reserved adds allocate nothing ({reserved} B)");
    }
}
