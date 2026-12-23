using System.Diagnostics;

namespace CodexEngine.Import;

/// <summary>
/// FBX, .blend and Collada through a Blender the person has installed, run without a window to write a .glb (blender_to_glb.py). The
/// result is kept by the hash of the source, so a change of settings does not convert again.
/// </summary>
static class BlenderConverter
{
    // Part of the kept file's name. Raise it when the script writes something else.
    const int Version = 1;
    static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);
    // (Blender takes the whole machine for itself)
    static readonly object one = new();

    public static byte[] ToGlb(ImportContext context)
    {
        string kept = Path.Combine(context.Project.State, "converted", $"{ImportManifest.Hash(context.ReadSource())}-{Version}.glb");
        if (File.Exists(kept)) return File.ReadAllBytes(kept);
        string blender = Find(context.Project) ?? throw new InvalidDataException(
            $"{Path.GetExtension(context.Source)} is read through Blender, which was not found: set the variable CODEX_BLENDER or \"Blender\" in {ImportProject.FileName} to its program, or export the model as .glb");
        lock (one)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(kept));
            string script = Path.Combine(context.Project.State, "blender_to_glb.py"), made = kept + ".tmp.glb";
            using (var from = typeof(BlenderConverter).Assembly.GetManifestResourceStream("blender_to_glb.py")) using (var to = File.Create(script)) from.CopyTo(to);
            var start = new ProcessStartInfo(blender) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string word in new[] { "--background", "--factory-startup", "--python-exit-code", "1", "--python", script, "--", context.Source, made }) start.ArgumentList.Add(word);
            try
            {
                using var process = Process.Start(start);
                var said = new List<string>();
                void Hear(string line) { if (line != null) lock (said) { said.Add(line); if (said.Count > 200) said.RemoveAt(0); } }
                process.OutputDataReceived += (_, e) => Hear(e.Data); process.ErrorDataReceived += (_, e) => Hear(e.Data);
                process.BeginOutputReadLine(); process.BeginErrorReadLine();
                var clock = Stopwatch.StartNew();
                while (!process.WaitForExit(200))
                {
                    if (clock.Elapsed < Longest && !context.Cancel.IsCancellationRequested) continue;
                    process.Kill(entireProcessTree: true);
                    context.Cancel.ThrowIfCancellationRequested();
                    throw new InvalidDataException($"Blender took longer than {Longest.TotalMinutes:0} minutes");
                }
                process.WaitForExit();
                if (process.ExitCode != 0 || !File.Exists(made)) lock (said) throw new InvalidDataException("Blender could not convert it: " + string.Join(" | ", said.Where(l => l.Trim().Length > 0).TakeLast(4)));
                File.Move(made, kept, true);
            }
            catch (System.ComponentModel.Win32Exception e) { throw new InvalidDataException($"Blender did not start ({blender}): {e.Message}", e); }
            finally { File.Delete(made); }
        }
        return File.ReadAllBytes(kept);
    }

    static string Find(ImportProject project)
    {
        if (Environment.GetEnvironmentVariable("CODEX_BLENDER") is { Length: > 0 } named) return named;
        if (!string.IsNullOrEmpty(project.Blender)) return Path.Combine(project.Root, project.Blender);
        string program = OperatingSystem.IsWindows() ? "blender.exe" : "blender";
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(f => f.Length > 0).Select(f => Path.Combine(f, program)).FirstOrDefault(File.Exists);
    }
}
