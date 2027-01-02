using System.Diagnostics;

namespace CodexEngine.Editor;

/// <summary>
/// A command line of the project's (Bake, Play) at work: a program of its own, started in the project's folder. Its output is
/// taken in line by line; the editor knows nothing of what it does.
/// </summary>
public sealed class ProjectCommand : IDisposable
{
    const int MostLines = 5000;

    readonly string root;
    readonly IReadOnlyDictionary<string, string> environment;
    readonly List<string> lines = new();
    /// <summary>Guards what a step that ends on another thread changes.</summary>
    readonly Lock step = new();
    Process process;
    bool stopped, let;
    int exitCode;
    volatile bool done, preparing;

    /// <summary>The command as it was run.</summary>
    public string Line { get; }
    public bool Running => !done;
    /// <summary>What has to come before the command is still at work.</summary>
    public bool Preparing => preparing && !done;
    /// <summary>It ended and said that all went well.</summary>
    public bool Succeeded => done && exitCode == 0;
    public int ExitCode => done ? exitCode : throw new InvalidOperationException("it still runs");

    ProjectCommand(string line, string root, bool read, IReadOnlyDictionary<string, string> environment, (string Line, Action Then)? first)
    {
        Line = line; this.root = root; this.environment = environment;
        if (first is not { } before) { Begin(line, read, End); return; }
        preparing = true;
        Begin(before.Line, true, code =>
        {
            lock (step)
            {
                if (code != 0 || stopped || let) { End(code != 0 ? code : -1); return; }
                try { before.Then?.Invoke(); process.Dispose(); Begin(line, read, End); preparing = false; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Take(e.Message); End(-1); }
            }
        });
    }

    void End(int code) { exitCode = code; done = true; }

    void Begin(string line, bool read, Action<int> then)
    {
        var (program, arguments) = Split(line);
        if (File.Exists(Path.Combine(root, program))) program = Path.GetFullPath(Path.Combine(root, program));
        var its = new Process
        {
            StartInfo = new(program, arguments) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = read, RedirectStandardOutput = read, RedirectStandardError = read },
            EnableRaisingEvents = true,
        };
        if (environment != null) foreach (var (name, value) in environment) its.StartInfo.Environment[name] = value;
        TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously), outputs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int open = 2;
        void Hear(string said) { if (said != null) Take(said); else if (Interlocked.Decrement(ref open) == 0) outputs.TrySetResult(); }
        its.Exited += (_, _) => exited.TrySetResult();
        if (read) { its.OutputDataReceived += (_, e) => Hear(e.Data); its.ErrorDataReceived += (_, e) => Hear(e.Data); }
        else outputs.TrySetResult();
        its.Start();
        process = its;
        if (read) { its.BeginOutputReadLine(); its.BeginErrorReadLine(); }
        // (what it started itself may keep its output open for good)
        exited.Task.ContinueWith(_ => Task.WhenAny(outputs.Task, Task.Delay(2000)).ContinueWith(_ =>
        {
            int code;
            // (let go of meanwhile: nobody asks)
            try { code = its.ExitCode; } catch (InvalidOperationException) { code = -1; }
            then(code);
        }));
    }

    /// <summary>Starts a command.</summary>
    /// <param name="read">Its output is kept (<see cref="Lines"/>); else it has none here and is left alone, as a game that plays is.</param>
    /// <param name="environment">Variables it gets besides the editor's own; what is private goes here and not on the line, which any program can read.</param>
    /// <param name="first">A command that has to go well before this one, in the same output, and what is done between the two (on another thread; an <see cref="InvalidOperationException"/> ends it).</param>
    public static ProjectCommand Start(string line, string root, bool read, IReadOnlyDictionary<string, string> environment = null, (string Line, Action Then)? first = null)
    {
        try { return new(line, root, read, environment, first); }
        catch (System.ComponentModel.Win32Exception e) { throw new InvalidOperationException($"{line}: {e.Message}", e); }
    }

    /// <summary>A project's command line with the scene and the place filled in.</summary>
    public static string Fill(string line, string scene, string at) => line.Replace("{scene}", scene).Replace("{at}", at);

    /// <summary>The program, in quotes or up to the first space, and the rest.</summary>
    public static (string Program, string Arguments) Split(string line)
    {
        line = line.Trim();
        int end = line.StartsWith('"') ? line.IndexOf('"', 1) : line.IndexOf(' ');
        if (end < 0) return (line.Trim('"'), "");
        return line[0] == '"' ? (line[1..end], line[(end + 1)..].Trim()) : (line[..end], line[end..].Trim());
    }

    void Take(string line)
    {
        lock (lines) { if (lines.Count == MostLines) lines.RemoveRange(0, MostLines / 10); lines.Add(line); said++; }
    }

    /// <summary>Counts what it says; with <see cref="Lines"/> asked for only when it is another, a long log costs nothing.</summary>
    public int Said => Volatile.Read(ref said);
    int said;

    /// <summary>What it has said so far.</summary>
    public string[] Lines { get { lock (lines) return lines.ToArray(); } }

    public void Stop() { lock (step) { stopped = true; try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } } }

    /// <summary>Lets go of it; it runs on. What waits for a first command to end is not started any more.</summary>
    public void Dispose() { lock (step) { let = true; process.Dispose(); } }
}
