using System.Diagnostics;
using System.Text;

namespace CodexEngine.Tools;

/// <summary>What a program said and how it ended.</summary>
public sealed record ShellResult(int Code, string Output, string Errors)
{
    public bool Good => Code == 0;
    /// <summary>What it said in the end, for a message.</summary>
    public string Said => (Errors.Trim().Length > 0 ? Errors : Output).Trim();
    /// <summary>The parts of an output written with <c>-z</c>.</summary>
    public string[] Parts => Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Runs git, dotnet and a project's own commands. Failing is an <see cref="InvalidDataException"/> that says what was said.</summary>
public static class Shell
{
    /// <param name="line">Gets each line as it comes, from any thread.</param>
    /// <param name="environment">Variables besides this program's own.</param>
    /// <param name="input">What the program reads.</param>
    public static ShellResult Run(string program, IEnumerable<string> arguments, string folder, Action<string> line = null, IReadOnlyDictionary<string, string> environment = null, string input = null) =>
        Run(new ProcessStartInfo(program, arguments), folder, line, environment, input);

    /// <summary>A line as it is typed in a console, for the commands in codex.project.json.</summary>
    public static ShellResult Line(string command, string folder, Action<string> line = null, IReadOnlyDictionary<string, string> environment = null) =>
        Run(OperatingSystem.IsWindows() ? new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", $"/d /s /c \"{command}\"") : new ProcessStartInfo("/bin/sh", ["-c", command]), folder, line, environment, null);

    static ShellResult Run(ProcessStartInfo start, string folder, Action<string> line, IReadOnlyDictionary<string, string> environment, string input)
    {
        start.WorkingDirectory = folder; start.UseShellExecute = false; start.CreateNoWindow = true;
        start.RedirectStandardOutput = start.RedirectStandardError = true; start.RedirectStandardInput = input != null;
        start.StandardOutputEncoding = start.StandardErrorEncoding = new UTF8Encoding(false);
        if (input != null) start.StandardInputEncoding = new UTF8Encoding(false);
        if (environment != null) foreach (var (name, value) in environment) start.Environment[name] = value;
        try
        {
            using var process = Process.Start(start);
            var output = Read(process.StandardOutput); var errors = Read(process.StandardError);
            if (input != null) { process.StandardInput.Write(input); process.StandardInput.Close(); }
            process.WaitForExit();
            return new(process.ExitCode, output.Result, errors.Result);
        }
        catch (System.ComponentModel.Win32Exception e) { throw new InvalidDataException($"{start.FileName} does not start: {e.Message}", e); }

        async Task<string> Read(StreamReader reader)
        {
            if (line == null) return await reader.ReadToEndAsync().ConfigureAwait(false);
            var all = new StringBuilder();
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } one) { all.Append(one).Append('\n'); if (one.Length > 0) line(one); }
            return all.ToString();
        }
    }

    // (nobody is there to answer a question in a window without a console; a sign-in window of git's own still comes)
    static readonly Dictionary<string, string> quiet = new() { ["GIT_TERMINAL_PROMPT"] = "0", ["LC_ALL"] = "C.UTF-8" };

    /// <summary>Runs git and gives what came of it, good or bad.</summary>
    public static ShellResult TryGit(string folder, params IEnumerable<string> arguments) => Run("git", ["-c", "core.quotepath=off", .. arguments], folder, null, quiet);

    /// <summary>Makes sure there is a git. On Windows one that is missing, or has no Git LFS, is installed, for which Windows asks for permission.</summary>
    public static void NeedGit(Action<string> log)
    {
        if (Has("--version") && (!OperatingSystem.IsWindows() || Has("lfs", "version"))) return;
        const string none = "git is not installed: get it from https://git-scm.com/download/win";
        if (!OperatingSystem.IsWindows()) throw new InvalidDataException("git is not installed");
        // (beside the program in CodexHub, else in the engine it lies in)
        string beside = Path.Combine(AppContext.BaseDirectory, "EnsureGit.ps1"), script = File.Exists(beside) ? beside : Workspace.EngineAbove(AppContext.BaseDirectory) is { } engine ? Path.Combine(engine, "Tools", "EnsureGit.ps1") : null;
        if (script == null) throw new InvalidDataException(none);
        var made = Run("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script], AppContext.BaseDirectory, log);
        // (this program's PATH is from before)
        foreach (string folder in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd") })
            if (File.Exists(Path.Combine(folder, "git.exe"))) { Environment.SetEnvironmentVariable("PATH", folder + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")); break; }
        if (!Has("--version")) throw new InvalidDataException(made.Good ? none : $"{none}\n{made.Said}");

        static bool Has(params string[] words)
        {
            try { return TryGit(Environment.CurrentDirectory, words).Good; }
            catch (InvalidDataException) { return false; }
        }
    }

    /// <summary>The output of git, without the end of its line; it must go well.</summary>
    public static string Git(string folder, params IEnumerable<string> arguments) => Asked(folder, arguments).Output.TrimEnd('\r', '\n');

    /// <summary>The names git writes for a call with <c>-z</c>.</summary>
    public static string[] GitNames(string folder, params IEnumerable<string> arguments) => Asked(folder, arguments).Parts;

    static ShellResult Asked(string folder, IEnumerable<string> arguments)
    {
        var result = TryGit(folder, arguments);
        return result.Good ? result : throw new InvalidDataException($"git {string.Join(' ', arguments.Take(3))}: {result.Said}");
    }

    public static ShellResult GitWithInput(string folder, string input, params IEnumerable<string> arguments) => Run("git", ["-c", "core.quotepath=off", .. arguments], folder, null, quiet, input);

    /// <summary>The dotnet that runs this, or the one on PATH.</summary>
    public static string DotNet => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host) ? host : "dotnet";

    public static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;

    /// <summary>Writes a file whole or not at all.</summary>
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path + ".new", text);
        File.Move(path + ".new", path, overwrite: true);
    }
}
