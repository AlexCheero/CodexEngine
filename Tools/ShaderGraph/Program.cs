// Shader graphs to effects:
//
//   CodexEngine.ShaderGraph --content <folder> [-I <folder>]... [--slang <folder>] [--anew] [Shaders/lava]...
//   CodexEngine.ShaderGraph --nodes          the kinds of nodes, as a table (Docs/ShaderGraph.md has it)
//   CodexEngine.ShaderGraph --every-node <folder> [-I <folder>]...   compiles graphs of every kind of node, for who adds one
//
// Every graph of the content folder that is not built as it now is, or those named: name.cfx beside name.shadergraph.json.
// -I: the engine's shaders; without any, those beside this project. --slang: where the sources are kept (obj/shadergraphs beside the content).

using CodexEngine.Runtime.ShaderGraphs;
using CodexEngine.Tools;

string content = null, slang = null, every = null;
var includes = new List<string>(); var names = new List<string>();
bool anew = false, wrong = false;
for (int i = 0; i < args.Length; i++)
{
    string Next() { if (i + 1 < args.Length) return args[++i]; wrong = true; return ""; }
    switch (args[i])
    {
        case "--content": content = Next(); break;
        case "--slang": slang = Next(); break;
        case "-I": includes.AddRange(Next().Split(';', StringSplitOptions.RemoveEmptyEntries)); break;
        case "--anew": anew = true; break;
        case "--every-node": every = Next(); break;
        case "--nodes": Nodes(); return 0;
        default: if (args[i].StartsWith('-')) wrong = true; else names.Add(args[i]); break;
    }
}
if (wrong || (content == null) == (every == null))
{
    Console.Error.WriteLine("usage: CodexEngine.ShaderGraph --content <folder> [-I <folder>]... [--slang <folder>] [--anew] [Shaders/name]...\n       CodexEngine.ShaderGraph --nodes | --every-node <folder> [-I <folder>]...");
    return 2;
}
if (includes.Count == 0)
    for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent)
        if (File.Exists(Path.Combine(at.FullName, "Rendering", "Shaders", "MaterialPasses.inc.slang"))) { includes.Add(Path.Combine(at.FullName, "Rendering", "Shaders")); includes.Add(Path.Combine(at.FullName, "Framework", "Shaders")); break; }
if (every != null)
{
    content = every; anew = true;
    Directory.CreateDirectory(every);
    foreach (var (name, graph) in EveryNode.Graphs()) graph.Save(Path.Combine(every, name));
}
content = Path.GetFullPath(content);
if (!Directory.Exists(content)) { Console.Error.WriteLine($"no folder {content}"); return 2; }
slang ??= Path.Combine(Path.GetDirectoryName(content.TrimEnd('/', '\\')) ?? content, "obj", "shadergraphs");
return GraphBuilder.Build(content, names, slang, includes, anew) == 0 ? 0 : 1;

static void Nodes()
{
    Console.WriteLine("| Node | Inputs | Outputs | |\n| --- | --- | --- | --- |");
    foreach (var group in ShaderGraphNodes.All.GroupBy(k => k.Group))
    {
        Console.WriteLine($"| **{group.Key}** | | | |");
        foreach (var kind in group)
            Console.WriteLine($"| `{kind.Name}` | {string.Join(", ", kind.In.Select(p => p.Name).Concat(kind.Settings.Select(s => $"*{s.Name}*")))} | {string.Join(", ", kind.Out.Select(p => p.Name))} | {kind.Help}{(kind.PixelOnly ? ". Pixels only" : "")} |");
    }
}
