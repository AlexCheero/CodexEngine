using System;
using System.Collections.Generic;

namespace CodexECS
{
    /// <summary>
    /// What one system states about its place in the tick, from its constructor: EcsSystem.Order(). The pipeline's list
    /// alone sets the order; a statement is an assertion about that list, checked when the pipeline is made
    /// (PipelineOrder) and never in a tick. A mark T is any type: an empty struct (struct NeighbourGridBuilt { }) or a
    /// component. It is only a key, nothing is registered.
    /// </summary>
    public sealed class SystemOrder
    {
        internal List<(Type Mark, bool Optional)> NeedsList;
        internal List<Type> MakesList, EndsList, AfterList, BeforeList;

        /// <summary>
        /// Some earlier system of this tick made T, and none ended it since. Optional: asked only when an active system
        /// of the sequence makes T at all, for a system that also runs in a part of the pipeline without the maker.
        /// </summary>
        public SystemOrder Needs<T>(bool optional = false)
        {
            (NeedsList ??= new List<(Type, bool)>()).Add((typeof(T), optional));
            return this;
        }

        /// <summary>After this system T is current for this tick.</summary>
        public SystemOrder Makes<T>() => Add(ref MakesList, typeof(T));

        /// <summary>T is not valid after this system. One that also makes T ends the old one and makes it anew.</summary>
        public SystemOrder Ends<T>() => Add(ref EndsList, typeof(T));

        /// <summary>This system stands after TSystem. Checked only when TSystem is active in the same sequence.</summary>
        public SystemOrder After<TSystem>() where TSystem : EcsSystem => Add(ref AfterList, typeof(TSystem));

        /// <summary>This system stands before TSystem. Checked only when TSystem is active in the same sequence.</summary>
        public SystemOrder Before<TSystem>() where TSystem : EcsSystem => Add(ref BeforeList, typeof(TSystem));

        private SystemOrder Add(ref List<Type> list, Type type)
        {
            (list ??= new List<Type>()).Add(type);
            return this;
        }
    }
}
