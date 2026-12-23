using System.Text.Json;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Editor;

/// <summary>What names a material: found by its file's name in the texts of the content folder and the scenes.</summary>
public static class MaterialUsers
{
    /// <summary>The files that name it, from the project's folder.</summary>
    public static List<string> Of(EditorProject project, string name)
    {
        string quoted = JsonSerializer.Serialize(name, AssetJson.Options), own = Path.GetFullPath(Path.Combine(project.Content, name));
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] endings = [MaterialFile.Extension, ModelFile.Extension, MeshMaterials.Extension, PrefabFile.Extension];
        void Look(string folder, Func<string, bool> wanted)
        {
            if (!Directory.Exists(folder)) return;
            foreach (string file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
            {
                if (!wanted(file) || Path.GetFullPath(file).Equals(own, StringComparison.OrdinalIgnoreCase)) continue;
                try { if (File.ReadAllText(file).Contains(quoted, StringComparison.OrdinalIgnoreCase)) found.Add(Path.GetRelativePath(project.Root, file).Replace('\\', '/')); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("editor: " + e.Message); }
            }
        }
        Look(project.Content, file => Array.Exists(endings, e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase)));
        Look(project.Prefabs.Folder, _ => true);
        Look(project.Scenes, _ => true);
        return found.ToList();
    }
}
