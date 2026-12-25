using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CodexEngine.Tools;

/// <summary>Where a game differs from the standard layout, and what to do about it.</summary>
/// <param name="Blocks">With it the game cannot be built with another engine checkout, so not linked and not checked.</param>
public sealed record LayoutFinding(string What, string Fix, bool Blocks = false)
{
    public override string ToString() => $"{What}: {Fix}";
}

/// <summary>The standard layout of a game (Docs/GameLayout.md), which is that of Templates/CodexGame. Games follow it; no tool makes exceptions.</summary>
public static class GameLayout
{
    // Engine/ as the first folder of a path, or after ../ or a property for a folder: "../Engine/Runtime", $(MSBuildThisFileDirectory)Engine\
    static readonly Regex ownEngine = new(@"(?:^|[""';\s>=]|\$\([\w.]+\)[/\\]?)(?:\.\.?[/\\])*Engine[/\\]", RegexOptions.Compiled),
        scriptEngine = new(@"(?<![\w\-./])Engine[/\\]|(?<=dp0|PSScriptRoot[/\\]|\./|\.\\)Engine[/\\]", RegexOptions.Compiled);

    public static List<LayoutFinding> Check(GameFolder game)
    {
        var found = new List<LayoutFinding>();
        void Say(string what, string fix, bool blocks = false) => found.Add(new(what, fix, blocks));
        bool Has(string path) => File.Exists(Path.Combine(game.Root, path));
        string Text(string path) => File.ReadAllText(Path.Combine(game.Root, path));
        var files = Shell.GitNames(game.Root, "ls-files", "-z", "-co", "--exclude-standard").Where(Has).ToArray();

        // ---- the engine: one place says where it is
        if (!Has("Directory.Build.props") || !Text("Directory.Build.props").Contains("CodexEngineRoot") || !Text("Directory.Build.props").Contains(GameFolder.LocalName))
            Say("Directory.Build.props does not say where the engine is", $"take the template's: it sets CodexEngineRoot and imports {GameFolder.LocalName}", blocks: true);
        foreach (string file in files.Where(f => f.EndsWith(".csproj") || f.EndsWith(".props") || f.EndsWith(".targets")))
        {
            if (file is "Directory.Build.props" or GameFolder.LocalName) continue;
            var text = Regex.Replace(Text(file), "<!--.*?-->", "", RegexOptions.Singleline);
            if (ownEngine.Matches(text).Count is > 0 and var count) Say($"{file} names the folder Engine {count} times", "write $(CodexEngineRoot) in its place", blocks: true);
        }
        // (a linked game would be built with the shared engine and drawn with the shaders of the pinned one)
        foreach (string file in files.Where(f => f.EndsWith(".slang")))
            if (Regex.IsMatch(Text(file), @"^\s*#include\s+""(?:\.\.?[/\\])*Engine[/\\]", RegexOptions.Multiline)) Say($"{file} includes shaders out of the folder Engine", "write the file's name alone: the engine's shader folders are searched", blocks: true);
        foreach (string file in files.Where(f => (f.EndsWith(".ps1") || f.EndsWith(".cmd") || f.EndsWith(".bat") || f.EndsWith(".sh")) && f != "Engine.ps1"))
            if (Text(file).Split('\n').Any(l => !Regex.IsMatch(l, @"^\s*(#|::|rem\b)", RegexOptions.IgnoreCase) && scriptEngine.IsMatch(l))) Say($"{file} names the folder Engine", "ask Engine.ps1 for it, as the template's scripts do");

        // ---- the projects
        if (game.Build == null || !Has(game.Build)) Say($"{GameFolder.FileName}: \"Build\" names no project", "name the simulation's, Game/<Name>.Game.csproj", blocks: true);
        else
        {
            if (!game.Build.Replace('\\', '/').StartsWith("Game/")) Say($"the simulation is {game.Build}", "it belongs into Game/");
            foreach (string outside in Referenced(Path.Combine(game.Root, game.Build)).Where(r => Regex.IsMatch(r, @"CodexEngine\.(Framework|Rendering|Devices|Ui|Import|Editor)")))
                Say($"the simulation references {outside}", "only the client may: Game/ has no window, picture or sound");
        }
        if (!game.Exports) Say($"{GameFolder.FileName} has no \"Export\" with a \"Project\"", "name the program's, Client/<Name>.csproj (Docs/Export.md)");
        else if (!Has(game.Program)) Say($"\"Export\" names {game.Program}, which is not there", "name the program's project", blocks: true);
        else if (!game.Program.Replace('\\', '/').StartsWith("Client/")) Say($"the program is {game.Program}", "it belongs into Client/");

        // ---- the content
        foreach (var (key, value, standard) in new[] { ("Content", game.Content, "Content"), ("Prefabs", game.Prefabs, "Content/Prefabs"), ("Scenes", game.Scenes, "Content/Scenes"), ("Particles", game.Particles, "Content/Particles") })
            if (value.Replace('\\', '/').Trim('/') != standard) Say($"\"{key}\" is {value}", $"use {standard} and leave the key out");
        if (game.Sources is not ["Art"]) Say(game.Sources.Length == 0 ? "no \"Sources\": source art is not imported by the engine" : $"\"Sources\" is {string.Join(", ", game.Sources)}", "put it into Art/ and write \"Sources\": [\"Art\"] (Docs/AssetImport.md)");
        foreach (string source in game.Sources) if (!Directory.Exists(Path.Combine(game.Root, source))) Say($"the source folder {source} is not there", "make it");
        if (game.Bake != null) Say("the game has a \"Bake\" of its own", "use the engine's, which leaves the key out, and put what it lacks into the engine");
        if (!files.Any(f => f.StartsWith("Content/Pipelines/") && f.EndsWith(".pipeline.json"))) Say("no pipeline in Content/Pipelines", "list the systems in a *.pipeline.json (Docs/AgentGuide.md, 4)");
        if (game.Play == null || game.Rebuild == null) Say($"{GameFolder.FileName} has no \"{(game.Play == null ? "Play" : "Rebuild")}\"", "take the template's: the editor starts and rebuilds the game with them, and artists get what they make");

        // ---- git
        foreach (var (file, line) in new[] { (".codex/x", ".codex/"), (GameFolder.LocalName, GameFolder.LocalName), ("x.local.slnx", "*.local.slnx") })
            if (!Shell.TryGit(game.Root, "check-ignore", "-q", file).Good) Say($".gitignore lets {line} through", "add it");
        return found;
    }

    static IEnumerable<string> Referenced(string project) =>
        XDocument.Load(project).Descendants("ProjectReference").Where(r => (string)r.Attribute("ReferenceOutputAssembly") != "false").Select(r => Path.GetFileName(((string)r.Attribute("Include") ?? "").Replace('\\', '/')));
}
