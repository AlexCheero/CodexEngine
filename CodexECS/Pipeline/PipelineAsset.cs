using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexECS
{
    /// <summary>
    /// One entry of a pipeline asset. Either a system (Name), or a group (Group): a named part of the pipeline with its
    /// own ordered entries, which are its Children or another asset's (Include). Active and NonPausable of a group hold
    /// for all that is below it.
    /// </summary>
    public sealed class PipelineEntry
    {
        /// <summary>A system: its full type name. Null for a group.</summary>
        public string Name { get; set; }
        /// <summary>A group: its name, with no '/' and used once among its siblings. Null for a system.</summary>
        public string Group { get; set; }
        /// <summary>A group whose entries are those another pipeline asset has in the same category: that asset's key.</summary>
        public string Include { get; set; }
        public bool Active { get; set; } = true;
        public bool NonPausable { get; set; }
        /// <summary>A group whose detached and job systems run on the calling thread (EcsPipeline.Node.Sequential). Written only when true.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Sequential { get; set; }
        /// <summary>A group's entries in tick order. Null for a system and for a group that includes.</summary>
        [JsonPropertyOrder(1)] public List<PipelineEntry> Children { get; set; }
    }

    /// <summary>A system of a pipeline asset with the flags it ends up with.</summary>
    /// <param name="Entry">The system's entry, with its own flags.</param>
    /// <param name="Path">The path of the group it stands in, as "Frame/Shadows"; empty when it stands in none.</param>
    /// <param name="Active">It and every group above it are active.</param>
    /// <param name="NonPausable">It or a group above it is non-pausable.</param>
    public readonly record struct PipelineLeaf(PipelineEntry Entry, string Path, bool Active, bool NonPausable);

    /// <summary>A group of an asset being built in code.</summary>
    public sealed class PipelineGroup
    {
        public PipelineEntry Entry { get; }

        internal PipelineGroup(PipelineEntry entry) => Entry = entry;

        public PipelineGroup Add(Type system, bool active = true, bool nonPausable = false)
        {
            Entry.Children.Add(PipelineAsset.SystemEntry(system, active, nonPausable));
            return this;
        }

        public PipelineGroup Add<TSystem>(bool active = true, bool nonPausable = false) where TSystem : EcsSystem =>
            Add(typeof(TSystem), active, nonPausable);

        /// <summary>Adds a group inside this one and returns the inner one.</summary>
        public PipelineGroup Group(string name, bool active = true, bool nonPausable = false) =>
            PipelineAsset.AddGroup(Entry.Children, name, active, nonPausable, new List<PipelineEntry>());

        /// <summary>Adds a copy of what another asset has in a category as a group inside this one, and returns this one.</summary>
        public PipelineGroup Include(string name, PipelineAsset other, ESystemCategory category)
        {
            PipelineAsset.AddGroup(Entry.Children, name, true, false, other.CopyOf(category));
            return this;
        }
    }

    /// <summary>
    /// The systems of a pipeline, in tick order per category, as an editor stores them. The file is a JSON object
    /// with one array per category: {"FixedUpdate":[{"Name":"Game.MoveSystem","Active":true,"NonPausable":false}]}.
    /// An entry can also be a group with entries of its own, to any depth:
    /// {"Group":"Move","Children":[...]}, or {"Group":"Move","Include":"Parts/Move"} for those of another asset.
    /// A tree ticks exactly as the flat list of its systems read from top to bottom.
    /// </summary>
    public sealed class PipelineAsset
    {
        private const string Ending = ".pipeline.json";

        private static readonly JsonSerializerOptions Format = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            MaxDepth = 1024 // (a group takes two levels)
        };

        private readonly Dictionary<ESystemCategory, List<PipelineEntry>> _systems =
            new Dictionary<ESystemCategory, List<PipelineEntry>>();
        // The full path it was loaded from: included keys are found beside it. Null for an asset made in code.
        private string _file;

        /// <summary>
        /// Whether Build, and afterwards PipelineHost.Switch, check the order the systems state (EcsSystem.Order). It is
        /// not part of the file.
        /// </summary>
        public bool CheckOrder { get; set; } = true;

        public PipelineAsset()
        {
            foreach (var category in SystemCatalog.Categories)
                _systems.Add(category, new List<PipelineEntry>());
        }

        /// <summary>The category's entries, to insert, remove and reorder with list calls.</summary>
        public List<PipelineEntry> this[ESystemCategory category] => _systems[category];

        public PipelineAsset Add(ESystemCategory category, Type system, bool active = true, bool nonPausable = false)
        {
            _systems[category].Add(SystemEntry(system, active, nonPausable));
            return this;
        }

        public PipelineAsset Add<TSystem>(ESystemCategory category, bool active = true, bool nonPausable = false)
            where TSystem : EcsSystem => Add(category, typeof(TSystem), active, nonPausable);

        /// <summary>Adds a group at the end of a category and returns it, to add its systems to.</summary>
        public PipelineGroup Group(ESystemCategory category, string name, bool active = true, bool nonPausable = false) =>
            AddGroup(_systems[category], name, active, nonPausable, new List<PipelineEntry>());

        /// <summary>
        /// Adds a copy of what another asset has in the category as a group at the end of it here. When the other was
        /// loaded from a file, what it includes itself is copied in too.
        /// </summary>
        public PipelineAsset Include(ESystemCategory category, string name, PipelineAsset other)
        {
            AddGroup(_systems[category], name, true, false, other.CopyOf(category));
            return this;
        }

        /// <summary>
        /// The group at a path such as "Frame/Shadows", or null. It does not look into groups that include another
        /// asset: those have no entries here.
        /// </summary>
        public PipelineEntry Find(ESystemCategory category, string path)
        {
            if (path == null)
                throw new ArgumentNullException(nameof(path));
            var entries = _systems[category];
            PipelineEntry found = null;
            foreach (var name in path.Split('/'))
            {
                found = name.Length == 0 ? null : entries?.Find(entry => entry.Group == name);
                if (found == null)
                    return null;
                entries = found.Children;
            }
            return found;
        }

        /// <summary>
        /// Adds the category's systems to the list in tick order, each with the group it stands in and its effective
        /// flags. Included assets are resolved as Build resolves them.
        /// </summary>
        public void Flatten(ESystemCategory category, List<PipelineLeaf> into, Func<string, PipelineAsset> include = null) =>
            Flatten(new Includes(this, include).Expand(category), "", true, false, into);

        private static void Flatten(List<PipelineEntry> entries, string path, bool active, bool nonPausable, List<PipelineLeaf> into)
        {
            foreach (var entry in entries)
            {
                bool runs = active && entry.Active, runsPaused = nonPausable || entry.NonPausable;
                if (entry.Group == null)
                    into.Add(new PipelineLeaf(entry, path, runs, runsPaused));
                else
                    Flatten(entry.Children, PathOf(path, entry.Group), runs, runsPaused, into);
            }
        }

        /// <summary>
        /// A copy that keeps, in order and in their groups, the entries whose system type passes the test: a subsystem
        /// can tick its own part of an authored pipeline. A group left with nothing in it is dropped, and what was
        /// included stands in the copy itself. Names resolve against SystemCatalog, included assets as in Build.
        /// </summary>
        public PipelineAsset Where(Func<Type, bool> keep, Func<string, PipelineAsset> include = null)
        {
            var subset = new PipelineAsset { CheckOrder = CheckOrder };
            var includes = new Includes(this, include);
            foreach (var category in SystemCatalog.Categories)
                subset._systems[category].AddRange(Where(includes.Expand(category), category, keep));
            return subset;
        }

        private static List<PipelineEntry> Where(List<PipelineEntry> entries, ESystemCategory category, Func<Type, bool> keep)
        {
            var kept = new List<PipelineEntry>();
            foreach (var entry in entries)
            {
                if (entry.Group != null)
                {
                    // (an expanded group is a copy already)
                    entry.Children = Where(entry.Children, category, keep);
                    if (entry.Children.Count > 0)
                        kept.Add(entry);
                    continue;
                }
                if (!SystemCatalog.Types.TryGetValue(entry.Name, out var type))
                    throw new InvalidOperationException(
                        $"Pipeline category {category} names '{entry.Name}', which is not an EcsSystem in any loaded assembly.");
                if (keep(type))
                    kept.Add(entry);
            }
            return kept;
        }

        /// <summary>Reads an asset's text. `file` is where it is kept, when it is: what it includes is found beside that.</summary>
        public static PipelineAsset Parse(string json, string file = null)
        {
            var asset = new PipelineAsset { _file = file == null ? null : Path.GetFullPath(file) };
            var read = JsonSerializer.Deserialize<Dictionary<string, List<PipelineEntry>>>(json, Format)
                ?? throw new InvalidDataException("The pipeline asset is empty.");
            foreach (var pair in read)
            {
                if (!Enum.TryParse<ESystemCategory>(pair.Key, out var category) || !asset._systems.ContainsKey(category))
                    throw new InvalidDataException($"Unknown pipeline category '{pair.Key}'.");
                if (pair.Value != null)
                    asset._systems[category].AddRange(pair.Value);
            }
            foreach (var category in SystemCatalog.Categories)
                if (ProblemIn(asset._systems[category], category, "") is { } problem)
                    throw new InvalidDataException(problem);
            return asset;
        }

        /// <summary>Reads an asset. The keys it includes are then files beside it: &lt;folder&gt;/&lt;key&gt;.pipeline.json.</summary>
        public static PipelineAsset Load(string path) => Parse(File.ReadAllText(path), path);

        /// <summary>Reads the asset a key included here names, as Build finds it without a resolver.</summary>
        public PipelineAsset Included(string key) => Load(FileOf(key));

        private string FileOf(string key) => _file == null
            ? throw new InvalidOperationException($"Nothing says where '{key}' is: the pipeline asset was not loaded from a file.")
            : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_file), key + Ending));

        public string ToJson()
        {
            var written = new Dictionary<string, List<PipelineEntry>>();
            // Draw is younger than the files: one that does not use it keeps the text it had.
            foreach (var category in SystemCatalog.Categories)
                if (category != ESystemCategory.Draw || _systems[category].Count > 0)
                    written.Add(category.ToString(), _systems[category]);
            return JsonSerializer.Serialize(written, Format);
        }

        public void Save(string path) => File.WriteAllText(path, ToJson());

        /// <summary>
        /// Creates every listed system through its constructor taking one EcsWorld and registers it in order, each
        /// group as a node of the pipeline. The names resolve against SystemCatalog. `include` gives the asset of an
        /// included key, for this asset and for those it includes; without it an asset loaded from a file takes the
        /// keys as files beside that file. At the end what the systems state about their order is checked, for each of
        /// PipelineOrder.Sequences: a PipelineOrderException names what is wrong, OrderWarnings keeps what is only odd.
        /// </summary>
        public EcsPipeline<ESystemCategory> Build(EcsWorld world, Func<string, PipelineAsset> include = null)
        {
            var pipeline = new EcsPipeline<ESystemCategory>(world, SystemCatalog.Categories);
            try
            {
                var includes = new Includes(this, include);
                foreach (var category in SystemCatalog.Categories)
                    Register(pipeline, category, includes.Expand(category), "");
                if (CheckOrder)
                    PipelineOrder.Verify(pipeline);
            }
            catch
            {
                pipeline.Dispose();
                throw;
            }
            return pipeline;
        }

        private static void Register(EcsPipeline<ESystemCategory> pipeline, ESystemCategory category, List<PipelineEntry> entries, string path)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.Group != null)
                {
                    pipeline.BeginGroup(category, entry.Group, entry.Active, entry.NonPausable).Sequential = entry.Sequential;
                    Register(pipeline, category, entry.Children, PathOf(path, entry.Group));
                    pipeline.EndGroup(category);
                    continue;
                }
                string place = PlaceOf(category, path, i);
                if (!SystemCatalog.Types.TryGetValue(entry.Name, out var type))
                    throw new InvalidOperationException(
                        $"Pipeline {place} names '{entry.Name}', which is not an EcsSystem in any loaded assembly.");
                var registration = pipeline.Register(category, w => Create(type, w, place), entry.Active, entry.NonPausable);
                if (category == ESystemCategory.Draw && registration.Kind >= SystemKind.DetachedBatch)
                    throw new InvalidOperationException($"Pipeline {place}: {PipelineOrder.NotInDraw(type)}");
            }
        }

        internal static PipelineEntry SystemEntry(Type system, bool active, bool nonPausable) =>
            new PipelineEntry { Name = system.FullName, Active = active, NonPausable = nonPausable };

        internal static PipelineGroup AddGroup(List<PipelineEntry> to, string name, bool active, bool nonPausable, List<PipelineEntry> children)
        {
            if (!IsGroupName(name))
                throw new ArgumentException($"'{name}' cannot name a pipeline group: a name is not empty and has no '/'.", nameof(name));
            if (to.Exists(entry => entry.Group == name))
                throw new ArgumentException($"There is a pipeline group '{name}' here already.", nameof(name));
            var added = new PipelineEntry { Group = name, Active = active, NonPausable = nonPausable, Children = children };
            to.Add(added);
            return new PipelineGroup(added);
        }

        /// <summary>The category's entries with nothing shared. Only an asset from a file can look up what it includes.</summary>
        internal List<PipelineEntry> CopyOf(ESystemCategory category) =>
            Copy(_file != null ? new Includes(this, null).Expand(category) : _systems[category]);

        private static List<PipelineEntry> Copy(List<PipelineEntry> entries) => entries?.ConvertAll(entry => new PipelineEntry
        {
            Name = entry.Name, Group = entry.Group, Include = entry.Include,
            Active = entry.Active, NonPausable = entry.NonPausable, Sequential = entry.Sequential, Children = Copy(entry.Children)
        });

        private static bool IsGroupName(string name) => !string.IsNullOrWhiteSpace(name) && !name.Contains('/');

        private static string PathOf(string path, string group) => path.Length == 0 ? group : path + "/" + group;

        private static string PlaceOf(ESystemCategory category, string path, int index) =>
            path.Length == 0 ? $"category {category} entry {index}" : $"category {category} group '{path}' entry {index}";

        /// <summary>The first thing wrong with the entries and those below them, or null.</summary>
        private static string ProblemIn(List<PipelineEntry> entries, ESystemCategory category, string path)
        {
            HashSet<string> groups = null;
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                string wrong = null;
                if (entry == null)
                    wrong = "is empty";
                else if (entry.Group == null)
                {
                    if (string.IsNullOrWhiteSpace(entry.Name))
                        wrong = "has no system name and no group name";
                    else if (entry.Sequential)
                        wrong = $"is the system '{entry.Name}' and is Sequential: only a group can be";
                    else if (entry.Children != null || entry.Include != null)
                        wrong = $"is the system '{entry.Name}' and has entries: only a group has Children or Include";
                }
                else if (entry.Name != null)
                    wrong = $"is both the system '{entry.Name}' and the group '{entry.Group}'";
                else if (!IsGroupName(entry.Group))
                    wrong = $"has the group name '{entry.Group}': a name is not empty and has no '/'";
                else if ((entry.Children == null) == (entry.Include == null))
                    wrong = $"is the group '{entry.Group}' with {(entry.Children == null ? "neither" : "both")} Children and Include: it has one of them";
                else if (entry.Include != null && string.IsNullOrWhiteSpace(entry.Include))
                    wrong = $"is the group '{entry.Group}' and includes an asset with no key";
                else if (!(groups ??= new HashSet<string>(StringComparer.Ordinal)).Add(entry.Group))
                    wrong = $"is a second group '{entry.Group}' in the same list";
                if (wrong != null)
                    return $"Pipeline {PlaceOf(category, path, i)} {wrong}.";
                if (entry.Children != null && ProblemIn(entry.Children, category, PathOf(path, entry.Group)) is { } below)
                    return below;
            }
            return null;
        }

        /// <summary>
        /// Looks up included assets for one call. Expand gives a category's entries checked and with the included ones in
        /// place: its groups are copies that all have Children, its systems are the assets' own entries.
        /// </summary>
        private sealed class Includes
        {
            private readonly PipelineAsset _asset;
            private readonly Func<string, PipelineAsset> _given;
            private readonly Dictionary<string, PipelineAsset> _found = new Dictionary<string, PipelineAsset>(StringComparer.Ordinal);
            // The assets being expanded, outermost first: what identifies each, and what a message calls it.
            private readonly List<(string Id, string Key)> _chain = new List<(string Id, string Key)>();

            public Includes(PipelineAsset asset, Func<string, PipelineAsset> given)
            {
                _asset = asset;
                _given = given;
                if (given == null && asset._file != null)
                {
                    string name = Path.GetFileName(asset._file);
                    _chain.Add((asset._file, name.EndsWith(Ending, StringComparison.OrdinalIgnoreCase) ? name[..^Ending.Length] : name));
                }
            }

            public List<PipelineEntry> Expand(ESystemCategory category) => Expand(_asset, category, "");

            private List<PipelineEntry> Expand(PipelineAsset asset, ESystemCategory category, string path)
            {
                if (ProblemIn(asset._systems[category], category, path) is { } problem)
                    throw new InvalidOperationException(problem);
                return Expand(asset, asset._systems[category], category, path);
            }

            private List<PipelineEntry> Expand(PipelineAsset asset, List<PipelineEntry> entries, ESystemCategory category, string path)
            {
                var expanded = new List<PipelineEntry>(entries.Count);
                foreach (var entry in entries)
                {
                    if (entry.Group == null)
                    {
                        expanded.Add(entry);
                        continue;
                    }
                    string inner = PathOf(path, entry.Group);
                    expanded.Add(new PipelineEntry
                    {
                        Group = entry.Group, Active = entry.Active, NonPausable = entry.NonPausable, Sequential = entry.Sequential,
                        Children = entry.Include == null
                            ? Expand(asset, entry.Children, category, inner)
                            : Included(asset, entry.Include, category, inner)
                    });
                }
                return expanded;
            }

            private List<PipelineEntry> Included(PipelineAsset from, string key, ESystemCategory category, string path)
            {
                string place = $"Pipeline category {category} group '{path}' includes '{key}'";
                if (_given == null && from._file == null)
                    throw new InvalidOperationException(
                        $"{place}, and nothing says where it is: the asset was not loaded from a file and no resolver was given.");
                string id = _given != null ? key : from.FileOf(key);
                bool again = _chain.Exists(link => link.Id == id);
                _chain.Add((id, key));
                if (again)
                    throw new InvalidOperationException(
                        $"{place}, which includes itself: {string.Join(" -> ", _chain.ConvertAll(link => link.Key))}.");
                if (!_found.TryGetValue(id, out var other))
                {
                    if (_given != null)
                        other = _given(key) ?? throw new InvalidOperationException($"{place}, which the resolver does not know.");
                    else
                    {
                        try { other = Load(id); }
                        catch (Exception exception)
                        {
                            throw new InvalidOperationException($"{place}, which cannot be read: {exception.Message}", exception);
                        }
                    }
                    _found.Add(id, other);
                }
                var entries = Expand(other, category, path);
                _chain.RemoveAt(_chain.Count - 1);
                return entries;
            }
        }

        private static EcsSystem Create(Type type, EcsWorld world, string place)
        {
            try
            {
                return (EcsSystem)Activator.CreateInstance(type, world);
            }
            catch (Exception exception)
            {
                var cause = exception is TargetInvocationException invocation && invocation.InnerException != null
                    ? invocation.InnerException
                    : exception;
                throw new InvalidOperationException(
                    $"Could not construct '{type.FullName}' for {place}. " +
                    "Systems need a public constructor taking one EcsWorld.", cause);
            }
        }
    }

    /// <summary>
    /// Drives a pipeline built from an asset the way a scene object would: init systems once, a tick per category,
    /// and the enable and disable categories around pausing.
    /// </summary>
    public sealed class PipelineHost : IDisposable
    {
        public EcsPipeline<ESystemCategory> Pipeline { get; }
        public EcsWorld World => Pipeline.World;
        public bool IsPaused => Pipeline.IsPaused;
        private readonly bool _checksOrder;

        public PipelineHost(EcsWorld world, PipelineAsset asset)
        {
            if (asset == null)
                throw new ArgumentNullException(nameof(asset));
            Pipeline = asset.Build(world);
            _checksOrder = asset.CheckOrder;
        }

        /// <summary>Ticks the Init category, then calls Init on the systems of every category.</summary>
        public void Start()
        {
            Pipeline.Tick(ESystemCategory.Init, true);
            foreach (var category in SystemCatalog.Categories)
                Pipeline.Initialize(category);
        }

        public void Tick(ESystemCategory category, bool force = false) => Pipeline.Tick(category, force);

        /// <summary>Ticks only the systems of one group (see Node). A caller that does so every frame keeps the node.</summary>
        public void Tick(ESystemCategory category, EcsPipeline<ESystemCategory>.Node node, bool force = false) =>
            Pipeline.Tick(category, node, force);

        /// <summary>The group at a path such as "Frame/Shadows" of a category. Throws when there is none.</summary>
        public EcsPipeline<ESystemCategory>.Node Node(ESystemCategory category, string path) =>
            Pipeline.Find(category, path) ?? throw new KeyNotFoundException($"Pipeline category {category} has no group '{path}'.");

        public void Pause()
        {
            if (IsPaused)
                return;
            Pipeline.Pause();
            Pipeline.Tick(ESystemCategory.OnDisable, true);
        }

        public void Unpause()
        {
            if (!IsPaused)
                return;
            Pipeline.Unpause();
            Pipeline.Tick(ESystemCategory.OnEnable);
        }

        /// <summary>
        /// Switches a system. The order is checked again: when an active system would now lack what it needs, the switch
        /// is put back and a PipelineOrderException says so. Switch readers off before what they need, and on after it,
        /// or put them in one group.
        /// </summary>
        public void Switch<TSystem>(ESystemCategory category, bool on) where TSystem : EcsSystem
        {
            var registration = Pipeline.GetRegistration<TSystem>(category);
            bool was = registration.Active;
            registration.Active = on;
            try { if (_checksOrder) PipelineOrder.Verify(Pipeline); }
            catch
            {
                registration.Active = was;
                throw;
            }
        }

        /// <summary>Switches a group, and with it everything below it, under the same check.</summary>
        public void Switch(ESystemCategory category, string path, bool on)
        {
            var node = Node(category, path);
            bool was = node.Active;
            node.Active = on;
            try { if (_checksOrder) PipelineOrder.Verify(Pipeline); }
            catch
            {
                node.Active = was;
                throw;
            }
        }

        public void Dispose() => Pipeline.Dispose();
    }
}
