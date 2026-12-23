using System.Text.Json;
using CodexEngine.Import;

namespace CodexEngine.Export;

/// <summary>The command line of an export: <c>codex-export</c>, and <c>CodexEditor.exe --export</c>.</summary>
public static class ExportCommand
{
    public const string Help = """
        codex-export [--project P] [options]
          Packs a project's game for players on Windows (Docs/Export.md), by "Export" in its codex.project.json.
          --project P     the project's folder or codex.project.json (else the one this folder is in)
          --out DIR       the folder it is put in, in place of "Out"; an export there is replaced
          --config C      the build configuration (Release)
          --version V     x.y.z, with a label if wanted: 1.2.0-beta
          --zip           also packs it into a zip beside the folder
          --symbols       keeps the debug symbols, in a folder beside it
          --console       the program keeps its console window
          --vc-runtime W  require (the default) or app-local
          --dotnet FILE   the dotnet with a .NET 10 SDK, in place of the one found
        """;

    /// <returns>0 when it is made, 1 when not, 2 when the call is wrong.</returns>
    public static int Run(string[] args)
    {
        string named = null, dotnet = null;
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
                case "--out" when value != null: { string to = Path.GetFullPath(value); over.Add(s => s.Out = to); i++; break; }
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
            var settings = ExportSettings.Load(project);
            foreach (var change in over) change(settings);
            new GameExport(project, settings, dotnet, Console.WriteLine).Run();
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or BadImageFormatException or JsonException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("codex-export: " + e.Message);
            return 1;
        }
    }
}
