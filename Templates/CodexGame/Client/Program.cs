using System.Globalization;
using System.Numerics;
using CodexGame.Client;

// CodexGame.exe [--scene name] [--at x,y,z[,yaw,pitch]]: the editor's PLAY gives both. The angles are in degrees.
string scene = "start";
Vector3? at = null;
float yaw = 0;
for (int i = 0; i + 1 < args.Length; i += 2)
{
    if (args[i] == "--scene" && args[i + 1].Length > 0) scene = args[i + 1];
    if (args[i] != "--at") continue;
    var n = new float[5];
    var parts = args[i + 1].Split(',');
    bool good = parts.Length is >= 3 and <= 5;
    for (int k = 0; good && k < parts.Length; k++) good = float.TryParse(parts[k], CultureInfo.InvariantCulture, out n[k]);
    if (good) { at = new(n[0], n[1], n[2]); yaw = n[3] * MathF.PI / 180; }
}
using var game = new GameClient(FindContent(), scene, at, yaw);
game.Run();

// An exported game has its content beside it, a build under the project uses the project's.
static string FindContent()
{
    string own = Path.Combine(AppContext.BaseDirectory, "Content");
    if (Directory.Exists(Path.Combine(own, "Baked"))) return own;
    for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        if (File.Exists(Path.Combine(folder.FullName, "codex.project.json"))) return Path.Combine(folder.FullName, "Content");
    return own;
}
