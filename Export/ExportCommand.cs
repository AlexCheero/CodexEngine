using System.Text.Json;
using CodexEngine.Import;

namespace CodexEngine.Export;

/// <summary>The command line of an export: <c>codex-export</c>, and <c>CodexEditor.exe --export</c>.</summary>
public static class ExportCommand
{
    public const string Help = """
        codex-export [--project P] [options]
          Packs a project's game for players (Docs/Export.md), by "Export" in its codex.project.json.
          --platform P    windows, linux, macos, android or ios, or several: linux,macos (else "Platform", windows when that says nothing)
          --project P     the project's folder or codex.project.json (else the one this folder is in)
          --out DIR       the folder it is put in, in place of "Out"; an export there is replaced
          --config C      the build configuration (Release)
          --version V     x.y.z, with a label if wanted: 1.2.0-beta
          --build-number N  the number of this build for the stores of phones: larger each time
          --zip           also packs the folder, into a file beside it
          --project-only  phones: only writes the project of the app, to be built by hand
          --symbols       keeps the debug symbols, in a folder beside it
          --console       the program keeps its console window
          --vc-runtime W  require (the default) or app-local
          --dotnet FILE   the dotnet with a .NET 10 SDK, in place of the one found
        """;

    /// <returns>0 when it is made, 1 when not, 2 when the call is wrong.</returns>
    public static int Run(string[] args)
    {
        string named = null, dotnet = null;
        var platforms = new List<ExportPlatform>();
        bool placed = false;
        var over = new List<Action<ExportSettings>>();
        for (int i = 0; i < args.Length; i++)
        {
            string value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                // (the editor's own word for this command)
                case "--export": break;
                case "--project" when value != null: named = value; i++; break;
                case "--dotnet" when value != null: dotnet = Path.GetFullPath(value); i++; break;
                // (from where it is typed, not from the project)
                case "--out" when value != null: { string to = Path.GetFullPath(value); over.Add(s => s.Out = to); placed = true; i++; break; }
                case "--platform" when Platforms(value) is { } those: platforms.AddRange(those.Except(platforms)); i++; break;
                case "--build-number" when int.TryParse(value, out int number) && number > 0: over.Add(s => s.BuildNumber = number); i++; break;
                case "--project-only": over.Add(s => s.ProjectOnly = true); break;
                case "--config" when value != null: over.Add(s => s.Configuration = value); i++; break;
                case "--version" when value != null: over.Add(s => s.Version = value); i++; break;
                case "--vc-runtime" when value is "require" or "app-local": over.Add(s => s.VcRuntime = value == "require" ? VcRuntimeExport.Require : VcRuntimeExport.AppLocal); i++; break;
                case "--zip": over.Add(s => s.Zip = true); break;
                case "--symbols": over.Add(s => s.Symbols = true); break;
                case "--console": over.Add(s => s.Console = true); break;
                case "--help" or "-h": Console.WriteLine(Help); return 0;
                default: Console.Error.WriteLine($"codex-export: {args[i]} is not known, or its value is missing or wrong"); Console.Error.WriteLine(Help); return 2;
            }
        }
        try
        {
            named ??= ImportProject.Above(Directory.GetCurrentDirectory());
            if (named == null) { Console.Error.WriteLine($"codex-export: no {ImportProject.FileName} here or above: name the project with --project"); return 2; }
            var project = ImportProject.Load(named);
            if (platforms.Count == 0) platforms.Add(ExportSettings.Load(project).Platform);
            foreach (var platform in platforms)
            {
                var settings = ExportSettings.Load(project);
                // (the file's folder is that of its own platform; a folder on the line is that of the one platform it names)
                bool another = platform != settings.Platform;
                foreach (var change in over) change(settings);
                settings.Platform = platform;
                if (settings.Out != null && (placed ? platforms.Count > 1 : another)) settings.Out = Path.TrimEndingDirectorySeparator(settings.Out) + "-" + platform.Word();
                new GameExport(project, settings, dotnet, Console.WriteLine).Run();
            }
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or BadImageFormatException or JsonException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("codex-export: " + e.Message);
            return 1;
        }
    }

    static List<ExportPlatform> Platforms(string words)
    {
        var found = new List<ExportPlatform>();
        foreach (string word in (words ?? "").Split(',')) if (ExportPlatforms.TryParse(word.Trim(), out var platform)) found.Add(platform); else return null;
        return found;
    }
}
