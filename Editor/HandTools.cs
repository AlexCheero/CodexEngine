using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using CodexEngine.Runtime.Terrains;

namespace CodexEngine.Editor;

/// <summary>The hand layer of a scene's ground from the command line, with no window: what waits for an answer, and the answer.</summary>
public static class HandTools
{
    public const string Words = "start, keep, drop, carry or fold";

    /// <summary>
    /// Does one of <see cref="Words"/>, or with null only lists. Returns the program's exit code: 2 when hand edits still lie over ground that was generated anew.
    /// </summary>
    /// <param name="tiles">The tiles answered, "3_-2,3_-1", or null: all.</param>
    /// <param name="all">With drop: every hand edit in them, not only those that overlap.</param>
    public static int Run(EditorProject project, string scene, string what, string tiles, bool all)
    {
        try
        {
            if (scene == null) throw new ArgumentException("--hand needs a scene: its name after it");
            string from = Path.Combine(project.Scenes, scene.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(from)) throw new ArgumentException($"no scene {from}");
            var files = new TerrainFiles(Path.Combine(project.Content, GroundOf(SceneSource.Open(from, project.Prefabs)) ?? throw new InvalidDataException($"{scene} has no terrain")));
            var of = tiles?.Split(',').Select(t => t.Split('_') is [var x, var z] && int.TryParse(x, out int tx) && int.TryParse(z, out int tz) ? (tx, tz) : throw new ArgumentException($"{t}: a tile is called <x>_<z>")).ToArray();
            if (what != "fold" && what != "start" && what != null && !files.HasHand) throw new InvalidOperationException($"{files.Folder} has no hand layer");
            switch (what)
            {
                case null: break;
                case "start": files.StartHand(); break;
                case "fold": Console.WriteLine($"{files.Fold()} tiles with hand edits are the ground itself now; the hand layer is gone"); return 0;
                case "keep" or "drop" or "carry": Console.WriteLine($"{files.Answer(Enum.Parse<HandAnswer>(what, true), of, all)} tiles changed"); break;
                default: throw new ArgumentException($"--answer {what}: {Words}");
            }
            if (!files.HasHand) { Console.WriteLine($"{files.Folder}: no hand layer; --answer start begins one"); return 0; }
            var open = files.Overlaps(of);
            foreach (var one in open) Console.WriteLine(one);
            Console.WriteLine($"{files.Folder}: {files.TilesByHand.Count} tiles with hand edits, {open.Count} overlaps");
            return open.Count > 0 ? 2 : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException) { Console.Error.WriteLine(e.Message); return 1; }
    }

    static string GroundOf(SceneSource source)
    {
        foreach (int id in source.World.Filter().With<TerrainRef>().Build()) if (source.World.Get<TerrainRef>(id).Folder is { IsEmpty: false } folder) return folder.ToString();
        return null;
    }
}
