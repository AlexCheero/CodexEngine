using Brutal.SlangApi;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.ShaderGraphs;

namespace CodexEngine.Tools;

/// <summary>Makes the effects of a content folder's graphs: <c>Shaders/lava.shadergraph.json</c> becomes <c>Shaders/lava.cfx</c>. The tool's work, and the editor's.</summary>
static class GraphBuilder
{
    /// <summary>The effect a graph becomes, from the content folder.</summary>
    public static string EffectOf(string graph, bool skinned = false) => graph[..^ShaderGraphFile.Extension.Length] + (skinned ? ".skinned.cfx" : ".cfx");

    /// <summary>All graphs of a content folder, by their names from it.</summary>
    public static string[] Graphs(string content) => Directory.Exists(content)
        ? [.. Directory.GetFiles(content, "*" + ShaderGraphFile.Extension, SearchOption.AllDirectories).Select(f => Path.GetRelativePath(content, f).Replace('\\', '/')).Order(StringComparer.Ordinal)] : [];

    /// <summary>
    /// Builds graphs that are not built as they now are, and says so on the console, what is wrong at its node. Returns how many failed.
    /// </summary>
    /// <param name="names">From the content folder, with or without the ending; none: all. Subgraphs have no effect and are left out.</param>
    /// <param name="slang">Where the sources go. They are kept: by them the next build knows what is as it was.</param>
    /// <param name="includes">The engine's Rendering/Shaders and Framework/Shaders.</param>
    public static int Build(string content, IReadOnlyList<string> names, string slang, List<string> includes, bool anew)
    {
        int failed = 0;
        var newest = includes.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.inc.slang")).Append(typeof(GraphBuilder).Assembly.Location).Where(File.Exists)
            .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max();
        IGlobalSession session = null;
        string Read(string file) => File.ReadAllText(Path.Combine(content, file));
        foreach (string given in names.Count > 0 ? names : Graphs(content))
        {
            string name = given.Replace('\\', '/');
            if (!name.EndsWith(ShaderGraphFile.Extension, StringComparison.OrdinalIgnoreCase)) name += ShaderGraphFile.Extension;
            try
            {
                var file = ShaderGraphFile.Parse(Read(name));
                if (file.Kind == ShaderGraphKind.Subgraph) { if (names.Count > 0) Console.WriteLine($"{name}: a subgraph has no effect of its own"); continue; }
                foreach (bool skinned in file.Skinned ? new[] { false, true } : [false])
                {
                    var made = ShaderGraphWriter.Write(file, name, Read, skinned);
                    if (made.Text == null) { Tell(name, made.Problems); failed++; break; }
                    string effect = EffectOf(name, skinned), source = Path.Combine(slang, Path.ChangeExtension(effect, ".slang")), target = Path.Combine(content, effect);
                    if (!anew && File.Exists(target) && File.Exists(source) && File.ReadAllText(source) == made.Text
                        && File.GetLastWriteTimeUtc(target) is var built && built >= File.GetLastWriteTimeUtc(source) && built >= newest) continue;
                    PrefabFile.SaveText(source, made.Text);
                    try
                    {
                        session ??= Slang.CreateGlobalSession();
                        byte[] bytes = EffectCompiler.Compile(session, Path.GetFullPath(source), includes, _ => { }, together: true);
                        File.WriteAllBytes(target, bytes);
                        Console.WriteLine($"{name} -> {effect} ({bytes.Length} bytes)");
                    }
                    catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { Tell(name, made.ReadErrors(e.Message, source)); failed++; break; }
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) { Console.Error.WriteLine($"{name}: error: {e.Message}"); failed++; }
        }
        return failed;
    }

    static void Tell(string name, List<GraphProblem> problems) { foreach (var problem in problems) Console.Error.WriteLine($"{name}: error: {problem}"); }

    /// <summary>Compiles one source written elsewhere (the editor's, which knows whose lines are whose); what the compiler says goes to the console as it is.</summary>
    public static int Compile(string source, string target, List<string> includes)
    {
        try
        {
            byte[] bytes = EffectCompiler.Compile(Slang.CreateGlobalSession(), Path.GetFullPath(source), includes, _ => { }, together: true);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target)));
            File.WriteAllBytes(target, bytes);
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { Console.WriteLine(e.Message); return 1; }
    }
}
