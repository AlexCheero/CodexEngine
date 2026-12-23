using System;
using System.Collections.Generic;

namespace CodexECS
{
    /// <summary>
    /// Told by a pipeline that is being profiled (EcsPipeline.Probe) before and after each system that ticks on the calling
    /// thread. What it does itself is not in the system's time. For what a pipeline cannot measure: a pass's time on the GPU.
    /// </summary>
    public abstract class SystemProbe
    {
        public abstract void Begin(EcsSystem system);
        public abstract void End(EcsSystem system);
    }

    /// <summary>What one system of a group took while the pipeline's Profile was on: averages over the group's ticks, in microseconds.</summary>
    public sealed class SystemMeasure
    {
        /// <summary>The full type name.</summary>
        public string Name { get; set; }
        /// <summary>The group of the tree it stands in, as "Frame/Shadows".</summary>
        public string Group { get; set; }
        public SystemKind Kind { get; set; }
        public int Stage { get; set; }
        public int Runs { get; set; }
        public double Took { get; set; }
        /// <summary>At the sync point before it.</summary>
        public double Sync { get; set; }
        /// <summary>Bytes allocated a tick; -1 for a batch or job system, whose threads are not counted.</summary>
        public double Bytes { get; set; }
        /// <summary>On the critical path: the group can only get faster by making this one faster or by freeing it from what it waits for.</summary>
        public bool Critical { get; set; }
        public bool Off { get; set; }
    }

    /// <summary>What a group took: its systems, and how its declared stages would run (Docs/EcsFirstPlaybook.md, 8).</summary>
    public sealed class GroupMeasure
    {
        public string Name { get; set; }
        public int Ticks { get; set; }
        public int Stages { get; set; }
        /// <summary>One system after another; along the critical path, which no number of threads can beat; and as it runs now.</summary>
        public double Serial { get; set; }
        public double Least { get; set; }
        public double Now { get; set; }
        public List<SystemMeasure> Systems { get; set; } = new List<SystemMeasure>();
    }

    public sealed partial class EcsPipeline<TGroup>
    {
        /// <summary>What Describe says about the times, as data: every group that ticked while Profile was on. Allocates; for tools.</summary>
        public List<GroupMeasure> Measure()
        {
            var all = new List<GroupMeasure>();
            foreach (var (group, state) in _groups)
            {
                int ticks = TicksOf(state);
                if (ticks == 0) continue;
                var list = state.Registrations;
                var stages = StagesOf(group);
                var made = new GroupMeasure { Name = group.ToString(), Ticks = ticks, Stages = stages.Count };
                var took = new List<double>();
                foreach (var unit in stages.Units)
                {
                    double spent = 0;
                    for (int i = unit.First; i < unit.End; i++)
                    {
                        var one = list[i];
                        double each = Microseconds(one.ProfiledTicks) / ticks;
                        spent += each;
                        made.Systems.Add(new SystemMeasure
                        {
                            Name = one.System.GetType().FullName, Group = one.Parent.Path, Kind = one.Kind, Stage = unit.Stage, Runs = one.ProfiledRuns, Took = each,
                            Sync = Microseconds(one.ProfiledSyncTicks) / ticks, Off = !one.Runs,
                            Bytes = one.Kind is SystemKind.Exclusive or SystemKind.InTurn ? (double)one.ProfiledBytes / ticks : -1
                        });
                    }
                    took.Add(spent);
                    made.Serial += spent;
                }
                var critical = new List<int>();
                made.Least = stages.CriticalPath(took, critical);
                foreach (int unit in critical)
                    for (int i = stages.Units[unit].First; i < stages.Units[unit].End; i++) made.Systems[i].Critical = true;
                made.Now = state.Plan != null && state.Plan.Ticks > 0 ? Microseconds(state.Plan.Wall) / state.Plan.Ticks : made.Serial;
                all.Add(made);
            }
            return all;
        }
    }
}
