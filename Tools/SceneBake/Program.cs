using System.Globalization;
using CodexEngine.Editor;

// Exit codes: 0 all is baked, 1 a scene is wrong, 2 the call or the project is.
const string Help = """
    codex-bake [scene ...] [options]
      Bakes scenes of a project into the cells SceneCells loads; none named: all of them.
      --project P         the project's folder or codex.project.json (else this folder)
      --cell metres       the side of a run-time cell (else the scene's own)
      --far metres,...    levels of coarser cells for far away: the smallest radius seen in each
    """;

string named = ".";
float? cell = null;
float[] far = null;
var scenes = new List<string>();
for (int i = 0; i < args.Length; i++)
    switch (args[i])
    {
        case "--project" when i + 1 < args.Length: named = args[++i]; break;
        case "--cell" when i + 1 < args.Length && float.TryParse(args[i + 1], CultureInfo.InvariantCulture, out float metres): cell = metres; i++; break;
        case "--far" when i + 1 < args.Length && Numbers(args[i + 1]) is { } levels: far = levels; i++; break;
        case "--help" or "-h": Console.WriteLine(Help); return 0;
        case var scene when !scene.StartsWith('-'): scenes.Add(scene); break;
        default: Console.Error.WriteLine($"codex-bake: {args[i]} is not known, or its value is missing or wrong"); Console.Error.WriteLine(Help); return 2;
    }

EditorProject project;
try { project = new EditorProject(named); }
catch (Exception e) when (e is EngineMismatchException or IOException or System.Text.Json.JsonException or UnauthorizedAccessException or BadImageFormatException) { Console.Error.WriteLine("codex-bake: " + e.Message); return 2; }
if (scenes.Count == 0) return BakeTools.Bake(project, null, cell: cell, far: far);
int worst = 0;
foreach (string scene in scenes) worst = Math.Max(worst, BakeTools.Bake(project, scene, cell: cell, far: far));
return worst;

static float[] Numbers(string text)
{
    var parts = text.Split(',');
    var numbers = new float[parts.Length];
    for (int i = 0; i < parts.Length; i++) if (!float.TryParse(parts[i], CultureInfo.InvariantCulture, out numbers[i])) return null;
    return numbers;
}
