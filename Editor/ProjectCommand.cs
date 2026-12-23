using System.Diagnostics;

namespace CodexEngine.Editor;

/// <summary>
/// A command line of the project's (Bake, Play) at work: a program of its own, started in the project's folder. Its output is
/// taken in line by line; the editor knows nothing of what it does.
/// </summary>
public sealed class ProjectCommand : IDisposable
{
    const int MostLines = 5000;

    readonly Process process;
    readonly List<string> lines = new();
    readonly TaskCompletionSource outputs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int open = 2;
    volatile bool done;

    /// <summary>The command as it was run.</summary>
    public string Line { get; }
    public bool Running => !done;
    /// <summary>It ended and said that all went well.</summary>
    public bool Succeeded => done && process.ExitCode == 0;
    public int ExitCode => process.ExitCode;

    ProjectCommand(string line, string root, bool read, IReadOnlyDictionary<string, string> environment)
    {
        Line = line;
        var (program, arguments) = Split(line);
        if (File.Exists(Path.Combine(root, program))) program = Path.GetFullPath(Path.Combine(root, program));
        process = new Process
        {
            StartInfo = new(program, arguments) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = read, RedirectStandardOutput = read, RedirectStandardError = read },
            EnableRaisingEvents = true,
        };
        if (environment != null) foreach (var (name, value) in environment) process.StartInfo.Environment[name] = value;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, _) => exited.TrySetResult();
        if (read) { process.OutputDataReceived += (_, e) => Take(e.Data); process.ErrorDataReceived += (_, e) => Take(e.Data); }
        else outputs.TrySetResult();
        process.Start();
        if (read) { process.BeginOutputReadLine(); process.BeginErrorReadLine(); }
        // (what it started itself may keep its output open for good)
        exited.Task.ContinueWith(_ => Task.WhenAny(outputs.Task, Task.Delay(2000)).ContinueWith(_ => done = true));
    }

    /// <summary>Starts a command.</summary>
    /// <param name="read">Its output is kept (<see cref="Lines"/>); else it has none here and is left alone, as a game that plays is.</param>
    /// <param name="environment">Variables it gets besides the editor's own; what is private goes here and not on the line, which any program can read.</param>
    public static ProjectCommand Start(string line, string root, bool read, IReadOnlyDictionary<string, string> environment = null)
    {
        try { return new(line, root, read, environment); }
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
        if (line == null) { if (Interlocked.Decrement(ref open) == 0) outputs.TrySetResult(); return; }
        lock (lines) { if (lines.Count == MostLines) lines.RemoveRange(0, MostLines / 10); lines.Add(line); said++; }
    }

    /// <summary>Counts what it says; with <see cref="Lines"/> asked for only when it is another, a long log costs nothing.</summary>
    public int Said => Volatile.Read(ref said);
    int said;

    /// <summary>What it has said so far.</summary>
    public string[] Lines { get { lock (lines) return lines.ToArray(); } }

    public void Stop() { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }

    /// <summary>Lets go of it; it runs on.</summary>
    public void Dispose() => process.Dispose();
}
