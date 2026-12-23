using CodexEngine.Runtime.Content;

namespace CodexEngine.Import;

/// <summary>
/// Importing beside other work: runs on a thread of its own, one after the other, asked for or because a source changed. What
/// happened is told by <see cref="Poll"/>, on the caller's thread. The editor and the tool's --watch have one.
/// </summary>
public sealed class ImportService : IDisposable
{
    readonly ImportProject project;
    readonly ImporterRegistry registry;
    readonly FolderWatch watch;
    readonly List<string> changed = new();
    readonly object gate = new();
    readonly CancellationTokenSource stop = new();
    readonly Queue<ImportOptions> wanted = new();
    readonly Queue<(ImportReport Report, string Error)> done = new();
    readonly List<ImportResult> results = new();
    Thread worker;
    bool working;

    /// <summary>Each source that was imported or failed, as it comes.</summary>
    public event Action<ImportResult> Imported;
    /// <summary>A run is over; <see cref="ImportReport.Changed"/> says what to show anew.</summary>
    public event Action<ImportReport> Finished;
    /// <summary>A run could not be done at all.</summary>
    public event Action<string> Failed;
    public bool Busy { get { lock (gate) return working || wanted.Count > 0; } }

    /// <param name="watching">Import again when a file under the sources changes.</param>
    public ImportService(ImportProject project, ImporterRegistry registry, bool watching)
    {
        this.project = project; this.registry = registry;
        if (watching) watch = new FolderWatch(project.Sources);
    }

    /// <summary>Asks for a run.</summary>
    public void Request(ImportOptions options)
    {
        lock (gate)
        {
            wanted.Enqueue(options);
            if (working) return;
            working = true;
            worker = new Thread(Work) { IsBackground = true, Name = "imports" };
            worker.Start();
        }
    }

    void Work()
    {
        while (true)
        {
            ImportOptions options;
            lock (gate) if (stop.IsCancellationRequested || !wanted.TryDequeue(out options)) { working = false; return; }
            try
            {
                var report = new ImportRun(project, registry).Run(options, result => { if (result.State != ImportState.UpToDate) lock (gate) results.Add(result); }, stop.Token);
                lock (gate) done.Enqueue((report, null));
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { lock (gate) done.Enqueue((null, e.Message)); }
        }
    }

    /// <summary>Raises the events for what happened since the last time, and starts a run when sources changed.</summary>
    public void Poll()
    {
        if (watch != null && watch.Poll(changed))
        {
            // (which ones is the run's to find: a settings file concerns a folder, an image the models that use it)
            changed.Clear();
            Request(new ImportOptions());
        }
        while (true)
        {
            ImportResult result = null;
            (ImportReport Report, string Error) finished = default;
            lock (gate)
            {
                if (results.Count > 0) { result = results[0]; results.RemoveAt(0); }
                else if (!done.TryDequeue(out finished)) return;
            }
            if (result != null) Imported?.Invoke(result);
            else if (finished.Report != null) Finished?.Invoke(finished.Report);
            else Failed?.Invoke(finished.Error);
        }
    }

    /// <summary>Stops watching and lets the run come to its end; an asset being made is given up.</summary>
    public void Dispose()
    {
        watch?.Dispose();
        stop.Cancel();
        worker?.Join(5000);
    }
}
