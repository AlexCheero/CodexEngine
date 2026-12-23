using CodexEngine.Import;

// Exit codes: 0 all is imported, 1 something failed or (--check) is out of date, 2 the call or the project is wrong.
const string Help = """
    codex-import [paths] [options]
      Imports the source files of a project (codex.project.json, "Sources") into its content folder.
      paths          files or folders under the sources, to import only those; a project's folder; none: all
      --project P    the project's folder or codex.project.json (else the one the first path or this folder is in)
      --watch        stay, and import again what changes, until Ctrl+C
      --force        import also what is up to date, and write over files that no import made
      --check        write nothing; exit with 1 when something is out of date (for build servers)
      --clean        delete what sources that are gone once became
      --list         the sources with their importer, state and files; writes nothing
      --importers    the endings that are read, and by what
      --jobs N       threads; else one for each processor
      --quiet        only failures
    """;

var paths = new List<string>();
string named = null;
bool watch = false, force = false, check = false, clean = false, list = false, importers = false, quiet = false;
int jobs = 0;
for (int i = 0; i < args.Length; i++)
    switch (args[i])
    {
        case "--project" when i + 1 < args.Length: named = args[++i]; break;
        case "--jobs" when i + 1 < args.Length && int.TryParse(args[i + 1], out jobs) && jobs > 0: i++; break;
        case "--watch": watch = true; break;
        case "--force": force = true; break;
        case "--check": check = true; break;
        case "--clean": clean = true; break;
        case "--list": list = true; break;
        case "--importers": importers = true; break;
        case "--quiet": quiet = true; break;
        case "--help" or "-h": Console.WriteLine(Help); return 0;
        case var other when !other.StartsWith('-'): paths.Add(Path.GetFullPath(other)); break;
        default: Console.Error.WriteLine($"codex-import: {args[i]} is not known, or its value is missing"); Console.Error.WriteLine(Help); return 2;
    }

try
{
    // A path that is a project itself stands for all of it.
    if (named == null && paths.Count == 1 && (Path.GetFileName(paths[0]) == ImportProject.FileName || File.Exists(Path.Combine(paths[0], ImportProject.FileName)))) { named = paths[0]; paths.Clear(); }
    foreach (string path in paths) if (!File.Exists(path) && !Directory.Exists(path)) { Console.Error.WriteLine($"codex-import: no {path}"); return 2; }
    string start = paths.Count == 0 ? Directory.GetCurrentDirectory() : Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0]);
    named ??= ImportProject.Above(start);
    if (named == null) { Console.Error.WriteLine($"codex-import: no {ImportProject.FileName} in {start} or above it"); return 2; }
    var project = ImportProject.Load(named);
    var registry = new ImporterRegistry();
    foreach (var assembly in project.LoadAssemblies(dll => Console.Error.WriteLine($"codex-import: {project.KeyOf(dll)} is not built, so its importers are not used"))) registry.Register(assembly);

    if (importers) { foreach (var (extension, entry) in registry.All) Console.WriteLine($"{extension,-8}{entry.Name} {entry.Version}"); return 0; }
    if (project.Sources.Length == 0) { Console.WriteLine($"{project.Name} names no \"Sources\" in its {ImportProject.FileName}: nothing to import"); return 0; }
    foreach (string source in project.Sources) if (!Directory.Exists(source)) Console.Error.WriteLine($"codex-import: no folder {project.KeyOf(source)}");
    foreach (string path in paths)
        if (!project.Sources.Contains(path) && project.SourceRootOf(path) == null) { Console.Error.WriteLine($"codex-import: {path} is not under the project's sources"); return 2; }

    var options = new ImportOptions { Force = force, Check = check || list, Clean = clean, Only = paths.Count > 0 ? paths : null, Jobs = jobs };
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    if (watch && !options.Check) return Watch(project, registry, options, stop.Token);
    ImportReport report;
    try { report = new ImportRun(project, registry).Run(options, list ? null : Tell, stop.Token); }
    catch (OperationCanceledException) { Console.Error.WriteLine("codex-import: stopped"); return 1; }
    if (list)
        foreach (var r in report.Results.OrderBy(r => r.Source, StringComparer.Ordinal))
        {
            Console.WriteLine($"{r.Source}  [{r.Importer}] {(r.State == ImportState.Failed ? "wrong: " + r.Error : r.State == ImportState.UpToDate ? "up to date" : r.Reason)}");
            foreach (string output in r.Outputs) Console.WriteLine("    " + output);
        }
    Sum(report);
    return report.Count(ImportState.Failed) > 0 || check && (report.Count(ImportState.OutOfDate) > 0 || report.Gone.Count > 0) ? 1 : 0;
}
catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or BadImageFormatException)
{
    Console.Error.WriteLine("codex-import: " + e.Message);
    return 2;
}

int Watch(ImportProject project, ImporterRegistry registry, ImportOptions first, CancellationToken stop)
{
    int failed = 0;
    using var service = new ImportService(project, registry, watching: true);
    service.Imported += Tell;
    service.Finished += report => { failed = report.Count(ImportState.Failed); if (report.Results.Exists(r => r.State != ImportState.UpToDate) || !quiet && report.Changed.Count > 0) Sum(report); };
    service.Failed += error => Console.Error.WriteLine("codex-import: " + error);
    service.Request(first);
    if (!quiet) Console.WriteLine($"watching {string.Join(", ", project.Sources.Select(project.KeyOf))}; Ctrl+C ends it");
    while (!stop.WaitHandle.WaitOne(100)) service.Poll();
    return failed > 0 ? 1 : 0;
}

// (called on the threads that import, one at a time. The form "file: error: text" is what MSBuild takes for an error of its own)
void Tell(ImportResult r)
{
    if (r.State == ImportState.Failed) Console.Error.WriteLine($"{r.Source}: error CXI1: {r.Error}");
    else if (!quiet && r.State != ImportState.UpToDate)
    {
        Console.WriteLine($"{r.Source}: {(r.State == ImportState.OutOfDate ? "out of date, " : "")}{r.Reason}{(r.State == ImportState.Imported ? $" -> {string.Join(", ", r.Outputs.Take(4))}{(r.Outputs.Count > 4 ? $" and {r.Outputs.Count - 4} more" : "")} ({r.Seconds:0.0} s)" : "")}");
        foreach (string warning in r.Warnings) Console.WriteLine($"{r.Source}: warning CXI2: {warning}");
    }
}

void Sum(ImportReport report)
{
    if (quiet && report.Count(ImportState.Failed) == 0) return;
    foreach (string gone in report.Gone) Console.WriteLine($"{gone}: gone, but its files are still in the content; --clean deletes them");
    int made = report.Count(ImportState.Imported), old = report.Count(ImportState.OutOfDate), bad = report.Count(ImportState.Failed);
    Console.WriteLine($"{report.Results.Count} sources: {(old > 0 ? $"{old} out of date, " : $"{made} imported, ")}{report.Count(ImportState.UpToDate)} up to date, {bad} failed");
}
