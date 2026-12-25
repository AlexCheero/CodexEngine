using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CodexEngine.Tools;

/// <summary>
/// <c>&lt;Game&gt;.local.slnx</c> of a linked game: the game's projects and those of the engine they reference, to edit and debug both in one window.
/// Not committed.
/// </summary>
static class LocalSolution
{
    const string Ending = ".local.slnx";

    static string FileOf(GameFolder game) => Path.Combine(game.Root, Path.GetFileName(game.Root) + Ending);

    public static void Delete(GameFolder game) => File.Delete(FileOf(game));

    public static void Write(GameFolder game, string engine)
    {
        var own = Directory.EnumerateFiles(game.Root, "*.slnx").Where(f => !f.EndsWith(Ending)).SelectMany(f => XDocument.Load(f).Descendants("Project").Select(p => (string)p.Attribute("Path")))
            .Concat([game.Build, game.Program, game.BuildEditor]).Where(p => p != null).Select(p => Path.GetFullPath(Path.Combine(game.Root, p))).Where(File.Exists).Distinct().ToList();
        var engines = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string project in own) Follow(project);
        new XDocument(new XElement("Solution",
            own.Select(p => new XElement("Project", new XAttribute("Path", From(p)))),
            new XElement("Folder", new XAttribute("Name", "/Engine/"), engines.Select(p => new XElement("Project", new XAttribute("Path", From(p))))))).Save(FileOf(game));

        string From(string path) => Path.GetRelativePath(game.Root, path).Replace('\\', '/');

        void Follow(string project)
        {
            foreach (var reference in XDocument.Load(project).Descendants("ProjectReference"))
            {
                // (the tools that only make content are no code of the game's)
                if ((string)reference.Attribute("Include") is not { } include || (string)reference.Attribute("ReferenceOutputAssembly") == "false") continue;
                include = include.Replace("$(CodexEngineRoot)", engine.TrimEnd('/', '\\') + "/").Replace('\\', '/');
                if (Regex.IsMatch(include, @"[$*;]")) continue;
                string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project), include));
                if (!File.Exists(path) || !path.StartsWith(engine + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { if (File.Exists(path) && !own.Contains(path)) Follow(path); continue; }
                if (engines.Add(path)) Follow(path);
            }
        }
    }
}
