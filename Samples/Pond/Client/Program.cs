using System.Globalization;
using System.Numerics;

namespace PondSample.Client;

/// <summary>What the game was started with: the editor's PLAY gives a scene and a place.</summary>
sealed record PondOptions(string Scene = "pond", Vector3? At = null, float Yaw = 0, int Tier = 1);

static class Program
{
    /// <summary>
    /// Pond.exe [--scene name] [--at x,y,z[,yaw,pitch]] [--tier 0..3]. The angles are in degrees, tier 0 is the finest picture.
    /// </summary>
    static int Main(string[] args)
    {
        var options = new PondOptions();
        for (int i = 0; i + 1 < args.Length; i += 2)
            switch (args[i])
            {
                case "--scene" when args[i + 1].Length > 0: options = options with { Scene = args[i + 1] }; break;
                case "--at" when Numbers(args[i + 1]) is { Length: >= 3 } at: options = options with { At = new(at[0], at[1], at[2]), Yaw = at.Length > 3 ? at[3] * MathF.PI / 180 : 0 }; break;
                case "--tier" when int.TryParse(args[i + 1], out int tier): options = options with { Tier = Math.Clamp(tier, 0, 3) }; break;
            }
        using var game = new PondClient(FindContent(), options);
        game.Run();
        return 0;
    }

    static float[] Numbers(string text)
    {
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var numbers = new float[parts.Length];
        for (int i = 0; i < parts.Length; i++) if (!float.TryParse(parts[i], CultureInfo.InvariantCulture, out numbers[i])) return null;
        return numbers;
    }

    /// <summary>An exported game has its content beside it, together with the engine's effects; a build under the project uses the project's.</summary>
    static string FindContent()
    {
        string own = Path.Combine(AppContext.BaseDirectory, "Content");
        if (Directory.Exists(Path.Combine(own, "Baked"))) return own;
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, "codex.project.json"))) return Path.Combine(at.FullName, "Content");
        return own;
    }
}
