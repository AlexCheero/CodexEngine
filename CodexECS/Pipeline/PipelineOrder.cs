using System;
using System.Collections.Generic;
using System.Text;

namespace CodexECS
{
    /// <summary>One system of a sequence and what it states, in tick order. A list with nothing in it may be null.</summary>
    public sealed class OrderFacts
    {
        public Type System;
        /// <summary>The path of the group it stands in; empty or null for none.</summary>
        public string Path;
        /// <summary>Where it is listed. 0 when the pipeline's groups are not categories.</summary>
        public ESystemCategory Category;
        /// <summary>It and every group above it are active. What is off states nothing.</summary>
        public bool Active;
        /// <summary>It is detached or a job system: a worker can run it.</summary>
        public bool OffThread;
        public List<(Type Mark, bool Optional)> Needs;
        public List<Type> Makes, Ends, After, Before;
    }

    /// <param name="Error">False: a warning.</param>
    /// <param name="System">The system whose statement does not hold.</param>
    /// <param name="Other">The other system it is about, or null.</param>
    /// <param name="Mark">The mark it is about, or null.</param>
    public readonly record struct OrderProblem(bool Error, string Text, Type System, Type Other, Type Mark)
    {
        /// <summary>The system's place in the sequence that was checked: a type can stand in it twice.</summary>
        public int At { get; init; }
    }

    /// <summary>A pipeline whose systems stand in an order that one of them says is wrong.</summary>
    public sealed class PipelineOrderException : Exception
    {
        /// <summary>The errors, without the warnings.</summary>
        public IReadOnlyList<OrderProblem> Problems { get; }

        public PipelineOrderException(IReadOnlyList<OrderProblem> problems) : base(TextOf(problems)) => Problems = problems;

        private static string TextOf(IReadOnlyList<OrderProblem> problems)
        {
            var text = new StringBuilder("The pipeline's systems are in a wrong order:");
            foreach (var problem in problems)
                text.Append('\n').Append(problem.Text);
            return text.ToString();
        }
    }

    /// <summary>
    /// Checks what systems state about their order (SystemOrder) against the order they are listed in. It works on facts
    /// alone, so an editor can run it on systems it never constructs.
    /// </summary>
    public static class PipelineOrder
    {
        /// <summary>
        /// The categories that tick one after another and share their marks. Marks carry neither from one sequence to
        /// another nor into the next tick. Reactive systems are never ticked and so in none.
        /// </summary>
        public static readonly ESystemCategory[][] Sequences =
        {
            new[] { ESystemCategory.Init },
            new[] { ESystemCategory.FixedUpdate, ESystemCategory.LateFixedUpdate },
            new[] { ESystemCategory.Update, ESystemCategory.LateUpdate, ESystemCategory.Draw },
            new[] { ESystemCategory.OnEnable },
            new[] { ESystemCategory.OnDisable }
        };

        private sealed class MarkState
        {
            /// <summary>The place of the system that made it last, and of the one that ended it since; -1 for none.</summary>
            public int MadeBy = -1, EndedBy = -1;
            /// <summary>A system needed it since it was made.</summary>
            public bool Used;
            /// <summary>A system needed it where it was not there, which is an error of its own.</summary>
            public bool Missed;
            public bool Current => MadeBy >= 0 && EndedBy < 0;
        }

        public static OrderFacts FactsOf(EcsSystem system, string path, ESystemCategory category, bool active)
        {
            var stated = system.Ordering;
            return new OrderFacts
            {
                System = system.GetType(), Path = path, Category = category, Active = active,
                OffThread = system is EcsJobSystem || system.Access is { IsDetached: true },
                Needs = stated?.NeedsList, Makes = stated?.MakesList, Ends = stated?.EndsList,
                After = stated?.AfterList, Before = stated?.BeforeList
            };
        }

        /// <summary>What is wrong with a system that is detached or a job in the category that draws.</summary>
        internal static string NotInDraw(Type system) =>
            $"{system.Name} can run on another thread, and what Draw does (the graphics device, the window, the interface) belongs to the calling one.";

        /// <summary>Adds what is wrong with one sequence, given in tick order.</summary>
        public static void Check(IReadOnlyList<OrderFacts> sequence, List<OrderProblem> problems)
        {
            // (a dictionary nothing is removed from gives its marks in the order they were first seen)
            var marks = new Dictionary<Type, MarkState>();
            MarkState StateOf(Type mark)
            {
                if (!marks.TryGetValue(mark, out var state))
                    marks.Add(mark, state = new MarkState());
                return state;
            }

            for (int i = 0; i < sequence.Count; i++)
            {
                var facts = sequence[i];
                if (!facts.Active)
                    continue;

                var offered = facts.Category != 0 ? SystemCatalog.CategoriesOf(facts.System) : 0;
                if (offered != 0 && (offered & facts.Category) == 0)
                    problems.Add(new OrderProblem(false, $"{NameOf(facts)} is a system of {offered}.", facts.System, null, null) { At = i });
                if (facts.OffThread && facts.Category == ESystemCategory.Draw)
                    problems.Add(new OrderProblem(true, NotInDraw(facts.System), facts.System, null, null) { At = i });

                if (facts.Needs != null)
                    foreach (var (mark, optional) in facts.Needs)
                    {
                        var state = StateOf(mark);
                        if (state.Current)
                        {
                            state.Used = true;
                            continue;
                        }
                        if (optional && MakerOf(sequence, mark, 0, true) < 0)
                            continue;
                        state.Missed = true;
                        problems.Add(Unmet(sequence, i, mark, state));
                    }

                if (facts.After != null)
                    foreach (var other in facts.After)
                        CheckSide(sequence, i, other, true, problems);
                if (facts.Before != null)
                    foreach (var other in facts.Before)
                        CheckSide(sequence, i, other, false, problems);

                // Ends before Makes: a system that states both replaces the mark.
                if (facts.Ends != null)
                    foreach (var mark in facts.Ends)
                    {
                        var state = StateOf(mark);
                        if (!state.Current)
                            problems.Add(new OrderProblem(false,
                                state.EndedBy >= 0
                                    ? $"{NameOf(facts)} ends {mark.Name}, which {NameOf(sequence[state.EndedBy])} ended already."
                                    : $"{NameOf(facts)} ends {mark.Name}, which no system before it makes.",
                                facts.System, state.EndedBy >= 0 ? sequence[state.EndedBy].System : null, mark) { At = i });
                        else
                            state.EndedBy = i;
                    }
                if (facts.Makes != null)
                    foreach (var mark in facts.Makes)
                    {
                        var state = StateOf(mark);
                        if (state.Current && !state.Used)
                            problems.Add(new OrderProblem(false,
                                $"{NameOf(facts)} makes {mark.Name}, which {NameOf(sequence[state.MadeBy])} made already and no system needed since: it is made twice.",
                                facts.System, sequence[state.MadeBy].System, mark) { At = i });
                        state.MadeBy = i;
                        state.EndedBy = -1;
                        state.Used = false;
                    }
            }

            foreach (var (mark, state) in marks)
                if (state.MadeBy >= 0 && !state.Used && !state.Missed)
                {
                    var maker = sequence[state.MadeBy];
                    problems.Add(new OrderProblem(false,
                        $"{NameOf(maker)} makes {mark.Name}, which no system after it states a need for: if nothing else uses what it does, it can be switched off.",
                        maker.System, null, mark) { At = state.MadeBy });
                }
        }

        private static OrderProblem Unmet(IReadOnlyList<OrderFacts> sequence, int at, Type mark, MarkState state)
        {
            string why;
            int other = state.EndedBy;
            if (other >= 0)
                why = $"which {NameOf(sequence[other])} ended before it";
            else if ((other = MakerOf(sequence, mark, at, true)) >= 0)
                why = other == at ? "which only it makes itself" : $"which {NameOf(sequence[other])} makes only after it";
            else if ((other = MakerOf(sequence, mark, 0, false)) >= 0)
                why = $"which {NameOf(sequence[other])} makes, and that is switched off";
            else
                why = "which no system of the sequence makes";
            return new OrderProblem(true, $"{NameOf(sequence[at])} needs {mark.Name}, {why}.",
                sequence[at].System, other >= 0 ? sequence[other].System : null, mark) { At = at };
        }

        // The first system from `from` on that makes the mark, among those that are active or those that are off; -1 for none.
        private static int MakerOf(IReadOnlyList<OrderFacts> sequence, Type mark, int from, bool active)
        {
            for (int i = from; i < sequence.Count; i++)
                if (sequence[i].Active == active && sequence[i].Makes != null && sequence[i].Makes.Contains(mark))
                    return i;
            return -1;
        }

        // A type can stand in both categories of a sequence: one of them on the right side is enough.
        private static void CheckSide(IReadOnlyList<OrderFacts> sequence, int at, Type other, bool after, List<OrderProblem> problems)
        {
            int wrong = -1;
            for (int i = 0; i < sequence.Count; i++)
            {
                if (i == at || !sequence[i].Active || sequence[i].System != other)
                    continue;
                if (i < at == after)
                    return;
                wrong = i;
            }
            if (wrong >= 0)
                problems.Add(new OrderProblem(true,
                    $"{NameOf(sequence[at])} must stand {(after ? "after" : "before")} {NameOf(sequence[wrong])}.",
                    sequence[at].System, other, null) { At = at });
        }

        /// <summary>
        /// Checks every sequence of a pipeline of categories. Errors throw and leave OrderWarnings as it was;
        /// otherwise the warnings are put there.
        /// </summary>
        internal static void Verify(EcsPipeline<ESystemCategory> pipeline)
        {
            var problems = new List<OrderProblem>();
            foreach (var sequence in Sequences)
                pipeline.CheckOrder(problems, category => category, sequence);
            var errors = problems.FindAll(problem => problem.Error);
            if (errors.Count > 0)
                throw new PipelineOrderException(errors);
            pipeline.OrderWarnings = problems;
        }

        private static string NameOf(OrderFacts facts)
        {
            string place = facts.Category != 0 ? facts.Category.ToString() : "";
            if (!string.IsNullOrEmpty(facts.Path))
                place += (place.Length > 0 ? " " : "") + facts.Path;
            return place.Length > 0 ? $"{facts.System.Name} ({place})" : facts.System.Name;
        }
    }
}
