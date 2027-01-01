using CodexEngine.Runtime.Scenes;

namespace CodexEngine.Editor;

/// <summary>The stock bake from the command line, with no window: what BAKE runs for a project without a bake of its own.</summary>
public static class BakeTools
{
    /// <summary>Bakes a scene, or with no name all of them. Returns the program's exit code.</summary>
    /// <param name="to">The folder to write, or null: <see cref="EditorProject.BakedOf"/>.</param>
    /// <param name="cell">The side of a run-time cell, or null: the scene's own source cell.</param>
    /// <param name="far">Coarser cells for far away, or null for those the project names (<see cref="EditorProject.Far"/>): the smallest radius in each level, as <see cref="SceneFar.Smallest"/>.</param>
    public static int Bake(EditorProject project, string scene, string to = null, float? cell = null, float[] far = null)
    {
        var keys = scene != null ? [scene] : SceneSource.Keys(project.Scenes);
        // (a game that makes its world while it is played has none, and its build is no failure)
        if (keys.Length == 0) { Console.WriteLine($"no scenes under {project.Scenes}: nothing to bake"); return 0; }
        if (to != null && keys.Length > 1) { Console.Error.WriteLine("--out is for one scene: name it"); return 1; }
        far ??= project.Far;
        int bad = 0;
        foreach (string key in keys)
            try
            {
                var source = SceneSource.Open(Path.Combine(project.Scenes, key.Replace('/', Path.DirectorySeparatorChar)), project.Prefabs);
                string folder = to ?? project.BakedOf(key);
                var report = SceneBake.Bake(source, folder, new() { Content = project.Content, CellSize = cell ?? source.CellSize, Far = far != null ? new SceneFar { Smallest = far } : null });
                foreach (string error in report.Errors) Console.Error.WriteLine(error);
                Console.WriteLine($"{key}: {report}{(report.Done ? " to " + folder : "")}");
                if (!report.Done) bad++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { Console.Error.WriteLine($"{key}: {e.Message}"); bad++; }
        return bad == 0 ? 0 : 1;
    }
}
