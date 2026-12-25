using System.Diagnostics;

namespace CodexEngine.Import;

public enum ImportState { UpToDate, Imported, Failed, /* only looked at */ OutOfDate }

/// <summary>What became of one source.</summary>
public sealed record ImportResult(string Source, ImportState State)
{
    /// <summary>Why it was imported, or has to be.</summary>
    public string Reason { get; init; }
    public string Error { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    /// <summary>Its files, from the content folder.</summary>
    public IReadOnlyList<string> Outputs { get; init; } = [];
    /// <summary>The importer's class name.</summary>
    public string Importer { get; init; }
    public double Seconds { get; init; }
}

public sealed class ImportReport
{
    public List<ImportResult> Results { get; init; } = new();
    /// <summary>Files of the content folder that hold something else than before, or are gone.</summary>
    public List<string> Changed { get; init; } = new();
    /// <summary>Sources in the manifest that are no longer there; <see cref="ImportOptions.Clean"/> takes away what they became.</summary>
    public List<string> Gone { get; init; } = new();
    public int Count(ImportState state) => Results.Count(r => r.State == state);
}

public sealed class ImportOptions
{
    /// <summary>Import also what is up to date, and write over files that no import made.</summary>
    public bool Force { get; init; }
    /// <summary>Only say what would be done.</summary>
    public bool Check { get; init; }
    /// <summary>Delete what sources that are gone, or are skipped now, once became.</summary>
    public bool Clean { get; init; }
    /// <summary>Only these files and what is under these folders (full paths), and the images the models among them use. Null: all.</summary>
    public IReadOnlyList<string> Only { get; init; }
    /// <summary>Threads; 0: one for each processor.</summary>
    public int Jobs { get; init; }
}

/// <summary>
/// Imports a project's sources: finds them, merges their settings, passes over those whose bytes, settings, importer and other files
/// are as they were, and imports the rest on plain threads. What a source becomes is written when all of it is made, so a failing one
/// leaves the last good files.
/// </summary>
public sealed class ImportRun
{
    sealed class Item
    {
        public string Source, Key, Asset, Hash, SettingsHash, Reason;
        public ImporterEntry Importer;
        public ImportSettings Settings;
        /// <summary>Said by the first model that uses it.</summary>
        public TextureKind Use;
        public List<ImportReference> References = new();
        public string Problem;
        public bool Wanted = true;
    }

    readonly ImportProject project;
    readonly ImporterRegistry registry;
    readonly object gate = new();
    /// <summary>The source each output is of.</summary>
    readonly Dictionary<string, string> owners = new(StringComparer.OrdinalIgnoreCase);

    public ImportRun(ImportProject project, ImporterRegistry registry) { this.project = project; this.registry = registry; }

    /// <param name="told">Each result as it comes, one at a time, on the threads that made them.</param>
    public ImportReport Run(ImportOptions options, Action<ImportResult> told = null, CancellationToken cancel = default)
    {
        using var alone = options.Check ? null : Alone(cancel);
        var manifest = ImportManifest.Load(project.Manifest);
        var hashes = new FileHashes(Path.Combine(project.State, "hashes.json"));
        var report = new ImportReport();
        var items = Plan(manifest, hashes, options, cancel);

        foreach (var (source, entry) in manifest.Assets) foreach (string output in entry.Outputs) owners.TryAdd(output, source);
        var pending = new Queue<Item>();
        foreach (var item in items.Where(i => i.Wanted))
        {
            var entry = manifest.Assets.GetValueOrDefault(item.Key);
            var shown = new ImportResult(item.Key, ImportState.UpToDate) { Reason = item.Reason, Importer = item.Importer.Importer.GetType().Name, Outputs = entry?.Outputs ?? [], Warnings = entry?.Warnings ?? [] };
            if (item.Problem != null) Tell(shown with { State = ImportState.Failed, Error = item.Problem });
            else if (item.Reason == null && !options.Force) Tell(shown);
            else if (options.Check) Tell(shown with { State = ImportState.OutOfDate });
            else { item.Reason ??= "asked for"; pending.Enqueue(item); }
        }
        var there = items.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        report.Gone.AddRange(manifest.Assets.Keys.Where(k => !there.Contains(k)));

        // What goes: left only by a source that no longer makes it, and taken up by none.
        var left = new List<string>();
        var again = pending.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = Math.Clamp(options.Jobs > 0 ? options.Jobs : Environment.ProcessorCount, 1, Math.Max(1, pending.Count));
        if (pending.Count > 0)
        {
            var threads = new Thread[count];
            for (int i = 0; i < count; i++) { threads[i] = new Thread(Work) { IsBackground = true, Name = "import " + i }; threads[i].Start(); }
            foreach (var thread in threads) thread.Join();
        }
        if (options.Check) return report;

        if (options.Clean)
        {
            foreach (string gone in report.Gone) { left.AddRange(manifest.Assets[gone].Outputs); manifest.Assets.Remove(gone); }
            report.Gone.Clear();
        }
        var kept = manifest.Assets.Values.SelectMany(e => e.Outputs).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string output in left.Where(o => !kept.Contains(o)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string path = Path.Combine(project.Content, output);
            if (!File.Exists(path)) continue;
            File.Delete(path);
            report.Changed.Add(output);
        }
        manifest.Save(project.Manifest);
        hashes.Save();
        cancel.ThrowIfCancellationRequested();
        return report;

        void Tell(ImportResult result) { lock (gate) { report.Results.Add(result); told?.Invoke(result); } }

        void Work()
        {
            while (!cancel.IsCancellationRequested)
            {
                Item item;
                lock (gate) if (!pending.TryDequeue(out item)) return;
                var clock = Stopwatch.StartNew();
                var result = new ImportResult(item.Key, ImportState.Imported) { Reason = item.Reason, Importer = item.Importer.Importer.GetType().Name };
                var context = new ImportContext
                {
                    Project = project, Source = item.Source, Settings = item.Settings, Asset = item.Asset, Use = item.Use, Cancel = cancel,
                    Images = path => TextureAsset(items, path),
                };
                try
                {
                    item.Importer.Importer.Import(context);
                    Claim(item, context, options.Force);
                    var changed = Write(context);
                    var entry = new ManifestEntry { Importer = Version(item.Importer), Source = item.Hash, Settings = item.SettingsHash, Outputs = context.Outputs.Keys.Order(StringComparer.Ordinal).ToList() };
                    foreach (string path in context.Dependencies) entry.Dependencies[project.KeyOf(path)] = hashes.Of(path);
                    foreach (var use in item.References) entry.References[project.KeyOf(use.Path)] = use.Use;
                    if (context.Warnings.Count > 0) entry.Warnings = context.Warnings;
                    lock (gate)
                    {
                        if (manifest.Assets.TryGetValue(item.Key, out var last)) left.AddRange(last.Outputs.Where(o => !context.Outputs.ContainsKey(o)));
                        manifest.Assets[item.Key] = entry;
                        report.Changed.AddRange(changed);
                    }
                    Tell(result with { Outputs = entry.Outputs, Warnings = context.Warnings, Seconds = clock.Elapsed.TotalSeconds });
                }
                catch (OperationCanceledException) { return; }
                // (whatever an importer, maybe a game's, does wrong is that asset's failure and not the run's)
                catch (Exception e) { Tell(result with { State = ImportState.Failed, Error = Said(e), Warnings = context.Warnings, Seconds = clock.Elapsed.TotalSeconds }); }
            }
        }

        // An output belongs to one source, and a file no import made is not written over.
        void Claim(Item item, ImportContext context, bool force)
        {
            foreach (var (output, data) in context.Outputs)
            {
                string path = Path.GetFullPath(Path.Combine(project.Content, output));
                // (a stale output is deleted, which must never be a source)
                if (project.SourceRootOf(path) != null) throw new InvalidDataException($"{output} would be written among the sources: give it another Folder");
                lock (gate)
                {
                    owners.TryGetValue(output, out string owner);
                    if (owner != null && owner != item.Key && there.Contains(owner) && (claimed.Contains(output) || !again.Contains(owner)))
                        throw new InvalidDataException($"{output} is also written by {owner}: give one of them another Name or Folder in its {ImportSettingsReader.FileEnding}");
                    if (owner == null && !force && File.Exists(path) && !Same(path, data))
                        throw new InvalidDataException($"{output} is there and no import made it: move it away, or import with --force to write over it");
                }
            }
            lock (gate)
            {
                foreach (string output in context.Outputs.Keys)
                {
                    if (!claimed.Add(output) && owners[output] != item.Key) throw new InvalidDataException($"{output} is also written by {owners[output]}");
                    owners[output] = item.Key;
                }
            }
        }
    }

    static string Version(ImporterEntry importer) => $"{importer.Name}/{importer.Version}";

    static string Said(Exception e) => e is InvalidDataException or IOException or UnauthorizedAccessException ? e.Message : $"{e.GetType().Name}: {e.Message}{Environment.NewLine}{e.StackTrace}";

    /// <summary>The sources with their settings, and why each has to be imported.</summary>
    List<Item> Plan(ImportManifest manifest, FileHashes hashes, ImportOptions options, CancellationToken cancel)
    {
        var items = new List<Item>();
        var reader = new ImportSettingsReader(registry.Sections);
        foreach (string root in project.Sources)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string path in Files(root))
            {
                cancel.ThrowIfCancellationRequested();
                if (ImportSettingsReader.IsSettings(path) || registry.For(path) is not { } importer) continue;
                var item = new Item { Source = path, Key = project.KeyOf(path), Importer = importer };
                try
                {
                    item.Settings = reader.For(path, root);
                    if (item.Settings.Skip) continue;
                    item.Hash = hashes.Of(path);
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { item.Problem = e.Message; }
                items.Add(item);
            }
        }

        // What models say of images comes first: it decides where those go and how they are stored.
        var bySource = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items) bySource[item.Source] = item;
        foreach (var item in items)
        {
            if (item.Problem != null) continue;
            var entry = manifest.Assets.GetValueOrDefault(item.Key);
            try
            {
                if (entry != null && entry.Source == item.Hash && entry.Importer == Version(item.Importer)) foreach (var (path, use) in entry.References) item.References.Add(new(project.PathOf(path), use));
                else foreach (var reference in item.Importer.Importer.References(item.Source)) item.References.Add(reference with { Path = Path.GetFullPath(reference.Path) });
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { item.Problem = e.Message; }
            foreach (var reference in item.References)
                if (bySource.TryGetValue(reference.Path, out var image) && image.Use == TextureKind.Auto) image.Use = reference.Use;
        }
        foreach (var item in items) if (item.Problem == null) item.Asset = AssetOf(item);
        foreach (var item in items)
        {
            if (item.Problem != null) continue;
            // (in the manifest's order, whichever they come in: read from the source or from there they give one hash)
            var words = item.References.DistinctBy(r => project.KeyOf(r.Path)).OrderBy(r => project.KeyOf(r.Path), StringComparer.Ordinal).Select(r => TextureAsset(bySource, r.Path) is { } its ? $"{project.KeyOf(r.Path)}>{its}" : "")
                .Append(item.Asset).Append(item.Use.ToString());
            if (item.Importer.Importer.Sections.Contains("Model")) words = words.Append(project.TextureFolder);
            item.SettingsHash = ImportManifest.Hash(item.Settings, item.Importer.Importer.Sections, words);
            item.Reason = ImportManifest.Reason(manifest.Assets.GetValueOrDefault(item.Key), Version(item.Importer), item.Hash, item.SettingsHash,
                key => hashes.Of(project.PathOf(key)), output => File.Exists(Path.Combine(project.Content, output)));
        }

        if (options.Only is { } only)
        {
            foreach (var item in items) item.Wanted = only.Any(o => item.Source.Equals(o, StringComparison.OrdinalIgnoreCase) || item.Source.StartsWith(Path.TrimEndingDirectorySeparator(o) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            foreach (var item in items.Where(i => i.Wanted).ToArray()) foreach (var use in item.References) if (bySource.TryGetValue(use.Path, out var image)) image.Wanted = true;
        }
        return items;
    }

    /// <summary>Files of a folder and those below it, in order; folders that begin with a dot are not looked into.</summary>
    static IEnumerable<string> Files(string folder)
    {
        foreach (string file in Directory.GetFiles(folder).Order(StringComparer.Ordinal)) if (Path.GetFileName(file)[0] != '.') yield return file;
        foreach (string inner in Directory.GetDirectories(folder).Order(StringComparer.Ordinal))
            if (Path.GetFileName(inner)[0] != '.') foreach (string file in Files(inner)) yield return file;
    }

    /// <summary>The asset's place: that of the source among the sources, and for an image a model uses the texture folder.</summary>
    string AssetOf(Item item)
    {
        string inside = Path.GetRelativePath(project.SourceRootOf(item.Source), Path.GetDirectoryName(item.Source)).Replace('\\', '/');
        string folder = item.Settings.Folder ?? (item.Use != TextureKind.Auto && item.Importer.Importer is TextureImporter ? project.TextureFolder : inside == "." ? "" : inside);
        folder = folder.Replace('\\', '/').Trim('/');
        string name = ImportContext.SafeName(item.Settings.Name ?? Path.GetFileNameWithoutExtension(item.Source));
        return folder.Length == 0 ? name : folder + "/" + name;
    }

    static string TextureAsset(List<Item> items, string path) => TextureAsset(items.Find(i => i.Source.Equals(path, StringComparison.OrdinalIgnoreCase)));
    static string TextureAsset(Dictionary<string, Item> items, string path) => TextureAsset(items.GetValueOrDefault(path));
    static string TextureAsset(Item image) => image is { Problem: null, Importer.Importer: TextureImporter } ? (image.Asset ?? "") + ".btex" : null;

    /// <summary>Writes the outputs that differ from the files there; returns which those were.</summary>
    List<string> Write(ImportContext context)
    {
        var changed = new List<string>();
        foreach (var (output, data) in context.Outputs)
        {
            string path = Path.Combine(project.Content, output);
            if (Same(path, data)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temporary, data); File.Move(temporary, path, true); }
            finally { File.Delete(temporary); }
            changed.Add(output);
        }
        return changed;
    }

    static bool Same(string path, byte[] data)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == data.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(data);
    }

    /// <summary>One run at a time in a project: the tool and the editor may both be watching it.</summary>
    FileStream Alone(CancellationToken cancel)
    {
        Directory.CreateDirectory(project.State);
        string path = Path.Combine(project.State, "lock");
        for (int tries = 0; ; tries++)
        {
            cancel.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (tries < 600) { Thread.Sleep(100); }
            catch (IOException e) { throw new IOException($"another import of {project.Name} has been running for a minute ({path})", e); }
        }
    }
}
