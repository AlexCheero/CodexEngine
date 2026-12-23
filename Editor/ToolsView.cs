using CodexEngine.EditorApi;
using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

/// <summary>What stands in place of the prefabs under TOOLS: exporting, and the commands and pages that extensions bring.</summary>
sealed class ToolsView : IDisposable
{
    readonly EditorUi ui;
    readonly ExportPanel export;
    public readonly ExtensionHost Extensions;
    /// <summary>The page of an extension that is shown, or null for exporting.</summary>
    ExtensionEntry page;

    public ToolsView(EditorProject project, EditorUi ui, Action<string, bool> say, Func<EntityDocument> current, Action<string> openPrefab)
    {
        this.ui = ui;
        export = new(project, ui, say);
        Extensions = new(project, ui, say, current, openPrefab);
    }

    static bool IsPage(ExtensionEntry entry) => !((EditorPanel)entry.Extension).Beside;

    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("top", at, EditorUi.Edge);
        ui.Label(page?.Name ?? "EXPORT", EditorUi.Ink);
        ui.EndPanel();
    }

    public void Draw(Rectangle left, Rectangle middle)
    {
        var catalog = Extensions.Catalog;
        ui.BeginPanel("tools", left);
        if (ui.Item(export.Running ? "EXPORT (at work)" : "EXPORT", page == null, help: "Packs the game for players")) page = null;
        if (catalog.Panels.Any(IsPage) && ui.Section("PANELS"))
            foreach (var entry in catalog.Panels) if (IsPage(entry) && ui.Item(entry.Name, page == entry, help: entry.Help ?? entry.From)) page = entry;
        if (catalog.Commands.Count > 0 && ui.Section("COMMANDS"))
            foreach (var entry in catalog.Commands) if (ui.Button(entry.Name, help: entry.Help ?? entry.From, enabled: entry.Fault == null)) Extensions.Run(entry);
        if (ui.Section("EXTENSIONS", help: "What the assemblies under EditorAssemblies in codex.project.json bring"))
        {
            if (!catalog.Any) ui.Paragraph("none: codex.project.json names no EditorAssemblies, or nothing was found in them (Docs/Editor.md)");
            foreach (var entry in catalog.All)
            {
                ui.Label($"{Kind(entry)}  {entry.Name}", entry.Fault != null ? EditorUi.Red : null);
                if (entry.Fault == null) continue;
                ui.Paragraph(entry.Fault.ToString(), EditorUi.Amber);
                if (ui.Button("TRY AGAIN: " + entry.Name, help: "It is called again, until it fails again")) entry.TryAgain();
            }
            foreach (string line in catalog.Problems) ui.Paragraph(line, EditorUi.Red);
        }
        ui.EndPanel();
        if (page == null) { export.Draw(middle); return; }
        ui.BeginPanel("tools page " + page.From, middle);
        Extensions.DrawPanel(page);
        ui.EndPanel();
    }

    static string Kind(ExtensionEntry entry) => entry.Extension switch
    {
        null => "command  ", EditorPanel => "panel    ", ComponentInspector => "inspector", FieldDrawer => "field    ", _ => "gizmo    ",
    };

    public void Dispose() => export.Dispose();
}
