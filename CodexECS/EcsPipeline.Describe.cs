using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace CodexECS
{
    // What a pipeline does and what it took, for people and for the editor. None of it is for a tick: it allocates.
    public sealed partial class EcsPipeline<TGroup>
    {
        /// <summary>The stages of a group, from its systems as they were made. A unit's First and End index the group's list.</summary>
        public PipelineStages StagesOf(TGroup group)
        {
            var facts = new List<StageFacts>();
            foreach (var registration in GetGroup(group).Registrations)
                facts.Add(new StageFacts
                {
                    Name = NameOf(registration.System), Kind = registration.Kind, Access = registration.Effective,
                    Joins = !(registration.System is EcsBatchSystem batch) || batch.JoinsGroup,
                    SyncPoint = registration.System is SyncPointSystem
                });
            return new PipelineStages(facts);
        }

        /// <summary>
        /// Writes, for each group that has systems, its entries in tick order: number, group of the tree, system, kind, and
        /// the entries it waits for with the components and resources that cause it; between them the sync points with their
        /// reason. After ticks with Profile on also what each took, and what the declarations would allow with as many
        /// threads as can be used: it tells whether more of them can help before anyone writes them.
        /// </summary>
        public void Describe(TextWriter to)
        {
            if (to == null)
                throw new ArgumentNullException(nameof(to));
            foreach (var (group, state) in _groups)
                if (state.Registrations.Count > 0)
                    Describe(to, group, state);
        }

        private void Describe(TextWriter to, TGroup group, GroupState state)
        {
            var list = state.Registrations;
            var stages = StagesOf(group);
            int ticks = TicksOf(state);
            var took = new List<double>();
            double serial = 0;
            foreach (var unit in stages.Units)
            {
                long spent = 0;
                for (int i = unit.First; i < unit.End; i++) spent += list[i].ProfiledTicks;
                took.Add(ticks > 0 ? Microseconds(spent) / ticks : 0);
                serial += took[^1];
            }
            to.WriteLine($"{group}: {list.Count} systems in {stages.Count} {(stages.Count == 1 ? "stage" : "stages")}");
            foreach (var unit in stages.Units)
            {
                if (unit.Sync != null && unit.First > 0)
                    to.WriteLine($"  -- sync point, {unit.Sync}");
                for (int i = unit.First; i < unit.End; i++)
                {
                    var registration = list[i];
                    string path = registration.Parent.Path;
                    to.Write($"  [{i}] {(path.Length > 0 ? path + "/" : "")}{NameOf(registration.System)}: {KindName(registration.Kind)}, stage {unit.Stage}");
                    if (unit.End - unit.First > 1) to.Write($", with [{unit.First}] to [{unit.End - 1}]");
                    if (!registration.Runs) to.Write(", off");
                    for (int k = 0; k < unit.Waits.Count; k++)
                    {
                        var (other, causes) = unit.Waits[k];
                        var names = causes.ConvertAll(PipelineStages.NameOf);
                        to.Write($"{(k == 0 ? ", waits for" : ",")} [{stages.Units[other].First}] ({string.Join(", ", names)})");
                    }
                    if (registration.ProfiledRuns > 0)
                    {
                        double perTick = Microseconds(registration.ProfiledTicks) / ticks;
                        to.Write(Text($", {Microseconds(registration.ProfiledTicks) / registration.ProfiledRuns:0.0} us a run, {(serial > 0 ? perTick / serial * 100 : 0):0}%"));
                    }
                    if (registration.ProfiledSyncTicks > 0)
                        to.Write(Text($", {Microseconds(registration.ProfiledSyncTicks) / Math.Max(1, ticks):0.0} us a tick at the sync point before it"));
                    to.WriteLine();
                }
            }
            if (ticks == 0)
                return;
            var each = new List<double>();
            var critical = new List<int>();
            double least = stages.CriticalPath(took, critical, each);
            for (int stage = 1; stage <= stages.Count; stage++)
            {
                double inOrder = 0;
                for (int i = 0; i < stages.Units.Count; i++)
                    if (stages.Units[i].Stage == stage) inOrder += took[i];
                to.WriteLine(Text($"  stage {stage}: {inOrder:0.0} us one after another, {each[stage - 1]:0.0} us along its critical path"));
            }
            to.WriteLine($"  critical path: {string.Join(", ", critical.ConvertAll(unit => "[" + stages.Units[unit].First + "]"))}");
            // (a group that does not tick in stages runs its entries one after another, so their sum is its time)
            double now = state.Plan != null && state.Plan.Ticks > 0 ? Microseconds(state.Plan.Wall) / state.Plan.Ticks : serial;
            to.WriteLine(Text($"  {serial:0.0} us one after another; with unlimited threads this cannot run faster than {least:0.0} us; it runs in {now:0.0} us now"));
        }

        /// <summary>
        /// Writes what the systems took while Profile was on, as JSON, for the editor (--profile): per group how many ticks,
        /// and per system in tick order its full name, group of the tree, runs and microseconds a tick.
        /// </summary>
        public void ExportProfile(string path)
        {
            using var file = File.Create(path);
            using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
            json.WriteStartObject();
            foreach (var (group, state) in _groups)
            {
                int ticks = TicksOf(state);
                if (ticks == 0) continue;
                json.WriteStartObject(group.ToString());
                json.WriteNumber("Ticks", ticks);
                if (state.Plan != null && state.Plan.Ticks > 0)
                    json.WriteNumber("Microseconds", Math.Round(Microseconds(state.Plan.Wall) / state.Plan.Ticks, 3));
                json.WriteStartArray("Systems");
                foreach (var registration in state.Registrations)
                {
                    json.WriteStartObject();
                    json.WriteString("Name", registration.System.GetType().FullName);
                    json.WriteString("Group", registration.Parent.Path);
                    json.WriteNumber("Runs", registration.ProfiledRuns);
                    json.WriteNumber("Microseconds", Math.Round(Microseconds(registration.ProfiledTicks) / ticks, 3));
                    json.WriteNumber("Sync", Math.Round(Microseconds(registration.ProfiledSyncTicks) / ticks, 3));
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndObject();
        }

        // Ticks are counted only where the group ticks in stages; elsewhere the system that ran most often tells.
        private static int TicksOf(GroupState state)
        {
            int ticks = state.Plan?.Ticks ?? 0;
            foreach (var registration in state.Registrations) ticks = Math.Max(ticks, registration.ProfiledRuns);
            return ticks;
        }

        private static double Microseconds(long ticks) => ticks * 1e6 / Stopwatch.Frequency;
        private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
        private static string NameOf(EcsSystem system) => PipelineStages.NameOf(system.GetType());

        private static string KindName(SystemKind kind) => kind switch
        {
            SystemKind.Exclusive => "exclusive", SystemKind.InTurn => "in turn", SystemKind.Batch => "batch",
            SystemKind.DetachedBatch => "detached batch", _ => "job"
        };
    }
}
