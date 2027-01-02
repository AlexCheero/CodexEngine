using System.Xml;
using System.Xml.Linq;
using CodexEngine.Tools;

namespace CodexEngine.Launcher;

/// <summary>How a project gets its editor: which engine makes it, the command that does, and where it is then.</summary>
public static class ProjectEditor
{
    /// <summary>The script of an engine that builds a game's components and the editor for them.</summary>
    static string Script(string engine) => Path.Combine(engine, "Tools", "EditProject.ps1");

    /// <summary>
    /// The engine the game is built with, since its editor has to be the same one's: what it is linked to, else what its Directory.Build.props
    /// names, else its submodule. A game that names none gets the launcher's.
    /// </summary>
    /// <param name="own">The launcher's engine, or null.</param>
    public static string EngineOf(GameFolder game, string own)
    {
        string named = game.Linked ?? Named(game.Root) ?? (Directory.Exists(game.OwnEngine) ? game.OwnEngine : null);
        if (named != null && !File.Exists(Script(named))) throw new InvalidDataException($"There is no engine in {named}: run \"git submodule update --init --recursive\" in {game.Root}, or codex link");
        return named ?? own ?? throw new InvalidDataException($"{game.Name} does not say which engine it uses, and this program lies in none");
    }

    /// <summary>The command that gets the engine of a game that was cloned without its submodule, or null: nothing is missing, or it cannot be got this way.</summary>
    /// <param name="own">The launcher's engine, whose script does it, or null.</param>
    public static string FetchLine(GameFolder game, string own)
    {
        string modules = Path.Combine(game.Root, ".gitmodules");
        if (own == null || game.Linked != null || File.Exists(Script(game.OwnEngine)) || (Named(game.Root) ?? game.OwnEngine) != game.OwnEngine || !File.Exists(modules)) return null;
        if (!File.ReadLines(modules).Any(l => l.Replace(" ", "").Trim() == "path=" + GameFolder.EngineName)) return null;
        return $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(own, "Tools", "GetEngine.ps1")}\" -Project \"{game.Root}\"";
    }

    /// <summary>The engine's place in the standard layout's Directory.Build.props, or null: no such file, or one that works it out in another way.</summary>
    static string Named(string root)
    {
        string props = Path.Combine(root, "Directory.Build.props");
        if (!File.Exists(props)) return null;
        try
        {
            string text = XDocument.Load(props).Descendants("CodexEngineRoot").FirstOrDefault()?.Value.Trim().Replace("$(MSBuildThisFileDirectory)", root + "/");
            return string.IsNullOrEmpty(text) || text.Contains("$(") ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(text))));
        }
        catch (XmlException e) { throw new InvalidDataException($"{props}: {e.Message}", e); }
    }

    /// <summary>The command that builds what the editor needs, and opens nothing.</summary>
    public static string BuildLine(GameFolder game, string engine) => $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{Script(engine)}\" -Project \"{game.Root}\" -NoOpen";

    public static string Program(string root) => Path.Combine(root, ".codex", "editor", "CodexEditor.exe");
    public static string OpenLine(string root) => $"\"{Program(root)}\" --project \"{root}\"";

    /// <summary>It was built before, so it can be opened as it is.</summary>
    public static bool IsBuilt(string root) => File.Exists(Program(root));

    /// <summary>The project's editor is running, whoever started it: Windows lets nobody write to it then, a build neither.</summary>
    public static bool IsOpen(string root)
    {
        if (!OperatingSystem.IsWindows() || !IsBuilt(root)) return false;
        try { using var _ = File.Open(Program(root), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}
