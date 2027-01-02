using CodexEngine.Export;
using CodexEngine.Import;
using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

/// <summary>EXPORT: what would be packed for players, the button that does it (this program again, with --export), and what that says.</summary>
sealed class ExportPanel(EditorProject project, EditorUi ui, Action<string, bool> say) : IDisposable
{
    ExportSettings settings;
    string error, version = "";
    bool zip, symbols, ended;
    /// <summary>By <see cref="ExportPlatform"/>: those to export for.</summary>
    readonly bool[] platforms = new bool[ExportPlatforms.All.Count];
    ProjectCommand run;
    int lines;

    public bool Running => run?.Running == true;

    /// <summary>Reads the project's file again.</summary>
    public void Read()
    {
        try
        {
            settings = ExportSettings.Load(ImportProject.Load(project.Root));
            (error, zip, symbols) = (null, settings.Zip, settings.Symbols);
            Array.Clear(platforms);
            platforms[(int) settings.Platform] = true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { settings = null; error = e.Message; }
    }

    public void Draw(Rectangle at)
    {
        if (settings == null && error == null) Read();
        if (run != null && !run.Running && !ended)
        {
            ended = true;
            say(run.Succeeded ? "exported: its place and size are at the end of the output" : $"the export ended with {run.ExitCode}: why is at the end of its output", !run.Succeeded);
        }
        int head = Math.Min(at.Height / 2, ui.Row * 16);
        ui.BeginPanel("export", new Rectangle(at.X, at.Y, at.Width, head));
        ui.Label("EXPORT: the game for players on the platforms chosen below (Docs/Export.md)", EditorUi.Ink);
        if (project.IsBundle) ui.Label("This copy came built and cannot be exported: ask a programmer", EditorUi.Amber);
        if (error != null) ui.Paragraph(error, EditorUi.Red);
        if (settings != null)
        {
            ui.Label($"program   {settings.Project ?? "none: name it in codex.project.json, \"Export\": { \"Project\": \"Game.csproj\" }"}", settings.Project == null ? EditorUi.Red : null);
            ui.Label($"product   {settings.Product}   {settings.Company}   icon: {settings.Icon ?? "the project's own"}");
            ui.Label($"to        {settings.Out ?? "Export/<program>"}   {settings.Configuration}   scenes: {settings.Scenes}   Visual C++ runtime: {settings.VcRuntime}");
            ui.Columns(ExportPlatforms.All.Count);
            foreach (var platform in ExportPlatforms.All)
                if (ui.Toggle(platform.Word(), platforms[(int) platform], platform.IsMobile() ? "Needs the platform's workload of .NET and the phone builds of the native libraries (Docs/Export.md, Phones)" : "Each platform goes to a folder of its own"))
                    platforms[(int) platform] = !platforms[(int) platform];
            ui.Columns(4);
            ui.Text("export version", ref version, settings.Version == null ? "version: the project's" : "version: " + settings.Version, clears: false);
            if (ui.Toggle("zip", zip, "Also packs the folder into a file beside it")) zip = !zip;
            if (ui.Toggle("symbols", symbols, "Keeps the debug symbols, in a folder beside the game")) symbols = !symbols;
            ui.Columns(4);
            if (ui.Button(Running ? "EXPORTING" : "EXPORT", Running, "Builds the game as players get it. What is not saved here is not in it", enabled: !Running && !project.IsBundle && settings.Project != null && platforms.Contains(true))) Start();
            if (ui.Button("STOP", help: "Ends the export; the last one stays as it was", enabled: Running)) run.Stop();
            if (ui.Button("READ AGAIN", help: "Reads codex.project.json again", enabled: !Running)) Read();
        }
        ui.EndPanel();
        ui.BeginPanel("export output", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head), EditorUi.Well);
        if (run != null)
        {
            var text = run.Lines;
            foreach (string line in text)
                if (!ui.SkipRow()) ui.Label(line.Replace('\t', ' '), line.StartsWith("codex-export:") || line.Contains(": error ") ? EditorUi.Red : line.StartsWith("warning:") ? EditorUi.Amber : null);
            // (it goes along with what is new)
            if (text.Length != lines) ui.ScrollHere();
            lines = text.Length;
        }
        ui.EndPanel();
    }

    void Start()
    {
        run?.Dispose();
        run = null;
        ended = false; lines = 0;
        string line = $"\"{Environment.ProcessPath}\" --export --project \"{project.Root}\"";
        line += " --platform " + string.Join(',', ExportPlatforms.All.Where(p => platforms[(int) p]).Select(p => p.Word()));
        // (only what a version can hold goes on the line)
        if (version.Trim() is { Length: > 0 } wanted)
        {
            if (!wanted.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+')) { say($"{wanted} is no version: 1.2.3 or 1.2.3-beta", true); return; }
            line += " --version " + wanted;
        }
        if (zip) line += " --zip";
        if (symbols) line += " --symbols";
        try { run = ProjectCommand.Start(line, project.Root, read: true); say("exporting", false); }
        catch (InvalidOperationException e) { say(e.Message, true); }
    }

    public void Dispose() { if (Running) run.Stop(); run?.Dispose(); }
}
