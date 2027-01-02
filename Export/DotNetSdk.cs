using System.Diagnostics;

namespace CodexEngine.Export;

/// <summary>
/// The .NET SDK that builds games: where it is on this PC, and how it is got when there is none. Tools/FindDotNet.ps1 looks in the same places and
/// does the download; programs that want it have it in their folder Toolchain.
/// </summary>
public static class DotNetSdk
{
    /// <summary>The least that builds the engine.</summary>
    const int Major = 10;

    static string FileName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    /// <summary>The dotnet that runs this, one named by DOTNET_ROOT, the one on PATH, an installed one, the one downloaded for this user, or an engine's own (.tools). Null: none with an SDK.</summary>
    public static string Find()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)) return host;
        List<string> folders = [Environment.GetEnvironmentVariable("DOTNET_ROOT"), .. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)];
        // (just installed, it is not on the PATH of what was already running)
        if (OperatingSystem.IsWindows()) folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexEngine", "tools", "sdk"));
        // (an editor is in its game's .codex, beside the game's engine)
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent) folders.AddRange([Path.Combine(at.FullName, ".tools", "sdk"), Path.Combine(at.FullName, "Engine", ".tools", "sdk")]);
        return folders.Select(In).FirstOrDefault(f => f != null);
    }

    /// <summary>The dotnet in a folder when it has an SDK that is new enough: a runtime alone cannot build.</summary>
    internal static string In(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        string file = Path.Combine(folder.Trim('"'), FileName);
        if (!File.Exists(file)) return null;
        // (a link on PATH points to where the SDKs are)
        string real = File.ResolveLinkTarget(file, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(file), sdks = Path.Combine(Path.GetDirectoryName(real), "sdk");
        return Directory.Exists(sdks) && Directory.EnumerateDirectories(sdks).Any(d => int.TryParse(Path.GetFileName(d).Split('.')[0], out int major) && major >= Major) ? real : null;
    }

    /// <summary>From now on this program and what it starts use that one: "dotnet" in a project's commands, and a game that brings no .NET of its own.</summary>
    public static void Use(string dotnet)
    {
        string folder = Path.GetDirectoryName(dotnet), path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (path.Split(Path.PathSeparator)[0] != folder) Environment.SetEnvironmentVariable("PATH", folder + Path.PathSeparator + path);
        Environment.SetEnvironmentVariable("DOTNET_ROOT", folder);
        Environment.SetEnvironmentVariable("DOTNET_ROOT_X64", folder);
        // (as Tools/InitializeToolchain.ps1 has it for the one it downloads: the packages it got are not got again)
        if (Path.GetFileName(folder) != "sdk") return;
        string tools = Path.GetDirectoryName(folder);
        foreach (var (name, value) in new[] { ("DOTNET_CLI_HOME", tools), ("NUGET_PACKAGES", Path.Combine(tools, "packages")), ("DOTNET_ADD_GLOBAL_TOOLS_TO_PATH", "false"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1") })
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))) Environment.SetEnvironmentVariable(name, value);
    }

    /// <summary>The command that downloads one, or null: this program does not bring the script, or this is not Windows. <see cref="Find"/> finds it afterwards.</summary>
    public static string FetchLine => OperatingSystem.IsWindows() && Script is var script && File.Exists(script) ? $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{script}\"" : null;
    static string Script => Path.Combine(AppContext.BaseDirectory, "Toolchain", "FindDotNet.ps1");

    public const string None = "no .NET 10 SDK on this PC: install it from https://dotnet.microsoft.com/download, then try again";

    /// <summary>The one found, else one it downloads, which takes minutes.</summary>
    public static string Need(Action<string> log)
    {
        if (Find() is { } there) return there;
        if (FetchLine == null) throw new InvalidDataException(None + " (or name one with --dotnet)");
        log("there is no .NET SDK on this PC yet: getting one");
        var start = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Script]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start);
        process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        process.WaitForExit();
        return process.ExitCode == 0 && Find() is { } fetched ? fetched : throw new InvalidDataException(None);
    }
}
