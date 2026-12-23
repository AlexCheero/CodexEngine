using System;
using System.Collections.Generic;

namespace CodexECS
{
    /// <summary>One system of a group as the stages see it. An editor makes them from compiled code, a pipeline from its systems.</summary>
    public sealed class StageFacts
    {
        public string Name;
        public SystemKind Kind;
        /// <summary>Its declaration with what follows from its order statements; null when it declares nothing.</summary>
        public ComponentAccess Access;
        /// <summary>A batch system that goes on with the group of the one before it.</summary>
        public bool Joins = true;
        /// <summary>It is a SyncPointSystem.</summary>
        public bool SyncPoint;
    }

    /// <summary>What the pipeline runs as one: a system, or the neighbouring batch systems [First, End) of a group.</summary>
    public sealed class StageUnit
    {
        public int First { get; internal set; }
        public int End { get; internal set; }
        public SystemKind Kind { get; internal set; }
        /// <summary>From 1. The units of a stage stand between the same two sync points.</summary>
        public int Stage { get; internal set; }
        /// <summary>Why there is a sync point before it, or null when there is none.</summary>
        public string Sync { get; internal set; }
        /// <summary>The units before it in its stage it conflicts with, by index, and the components and resources that cause it.</summary>
        public List<(int Unit, List<Type> Causes)> Waits { get; } = new List<(int Unit, List<Type> Causes)>();
        internal ComponentAccess Access;
    }

    /// <summary>
    /// The stages of a group's list: where its sync points are and what waits for what. They follow from the list and the
    /// declarations alone, so this says what EcsPipeline does with any number of threads.
    /// </summary>
    public sealed class PipelineStages
    {
        public List<StageUnit> Units { get; } = new List<StageUnit>();
        public int Count { get; }

        public PipelineStages(IReadOnlyList<StageFacts> systems)
        {
            string left = null;
            for (int i = 0; i < systems.Count;)
            {
                var first = systems[i];
                int end = i + 1;
                bool batch = first.Kind == SystemKind.Batch || first.Kind == SystemKind.DetachedBatch;
                while (batch && end < systems.Count && systems[end].Kind == first.Kind && systems[end].Joins) end++;
                var unit = new StageUnit { First = i, End = end, Kind = first.Kind };
                if (first.Kind == SystemKind.Exclusive)
                    unit.Sync = first.SyncPoint ? "a sync point of the list" : $"exclusive: {first.Name} declares nothing";
                else if (first.Kind == SystemKind.Batch)
                    unit.Sync = "batch group not detached: " + NamesOf(systems, i, end);
                else
                    unit.Sync = left;
                left = first.Kind == SystemKind.Batch ? unit.Sync : null;
                if (Count == 0 || unit.Sync != null) Count++;
                unit.Stage = Count;
                if (first.Access != null)
                {
                    unit.Access = new ComponentAccess();
                    for (int k = i; k < end; k++)
                        if (systems[k].Access != null) unit.Access.Include(systems[k].Access);
                    for (int k = Units.Count - 1; k >= 0 && Units[k].Stage == Count; k--)
                        if (Units[k].Access != null && Units[k].Access.ConflictsWith(unit.Access))
                            unit.Waits.Insert(0, (k, unit.Access.CausesWith(Units[k].Access)));
                }
                Units.Add(unit);
                i = end;
            }
        }

        private static string NamesOf(IReadOnlyList<StageFacts> systems, int first, int end)
        {
            var names = new List<string>();
            for (int i = first; i < end; i++) names.Add(systems[i].Name);
            return string.Join(", ", names);
        }

        /// <summary>A type's name as code writes it.</summary>
        public static string NameOf(Type type) => !type.IsGenericType ? type.Name
            : $"{type.Name.Split('`')[0]}<{string.Join(", ", Array.ConvertAll(type.GetGenericArguments(), NameOf))}>";

        /// <summary>
        /// How long the units take with as many threads as they can use, from what each takes, and which of them make up
        /// that time: shortening any other gains nothing. A detached group or job starts when the calling thread has come
        /// to it and what it conflicts with is done; the others run on the calling thread one after another. `stages`,
        /// when given, gets the time of each stage.
        /// </summary>
        public double CriticalPath(IReadOnlyList<double> took, List<int> path, List<double> stages = null)
        {
            // For each unit when it ends and which unit it had to wait for; the calling thread is where its last unit ended.
            var ends = new double[Units.Count];
            var after = new int[Units.Count];
            double caller = 0;
            int callerUnit = -1, latest = -1, stageOf = 0;
            double stageBegan = 0;
            for (int i = 0; i < Units.Count; i++)
            {
                var unit = Units[i];
                if (unit.Stage != stageOf || unit.Kind == SystemKind.Batch || unit.Kind == SystemKind.Exclusive)
                {
                    if (latest >= 0 && ends[latest] > caller) (caller, callerUnit) = (ends[latest], latest);
                    if (unit.Stage != stageOf && stageOf != 0)
                    {
                        stages?.Add(caller - stageBegan);
                        stageBegan = caller;
                    }
                    stageOf = unit.Stage;
                }
                double start = caller;
                after[i] = callerUnit;
                foreach (var (other, _) in unit.Waits)
                    if (ends[other] > start) (start, after[i]) = (ends[other], other);
                ends[i] = start + took[i];
                if (latest < 0 || ends[i] > ends[latest]) latest = i;
                if (unit.Kind != SystemKind.Job && unit.Kind != SystemKind.DetachedBatch) (caller, callerUnit) = (ends[i], i);
            }
            double all = latest < 0 ? 0 : ends[latest];
            if (stageOf != 0) stages?.Add(all - stageBegan);
            for (int i = latest; i >= 0; i = after[i]) path?.Insert(0, i);
            return all;
        }
    }
}
